using System.Text.Json;
using eWeb.Core;
using Microsoft.Web.WebView2.Core;

namespace eWeb.Chromium;

/// <summary>
/// Finds the readable text of a page. The script runs where the page could interfere with it, so what comes back is
/// treated as text from a stranger: it is checked, shortened and only ever shown as plain text.
/// </summary>
internal static class ArticleReader
{
    private const int MaxBlocks = 4000;
    private const int MaxBlockLength = 20_000;
    private const int MaxLength = 1_000_000;

    private const string Script = """
        (() => {
          const skipped = 'nav,aside,footer,form,script,style,noscript,template,button,select,svg,iframe,dialog,[hidden],[aria-hidden=true],[role=navigation],[role=complementary],[role=dialog]';
          const clean = text => text.replace(/\s+/g, ' ').trim();
          const scores = new Map();
          for (const paragraph of document.querySelectorAll('p, pre')) {
            const length = clean(paragraph.textContent).length;
            if (length < 40 || paragraph.closest(skipped)) continue;
            let weight = 1;
            for (let box = paragraph.parentElement; box && weight >= 0.2; box = box.parentElement, weight *= 0.6) scores.set(box, (scores.get(box) || 0) + length * weight);
          }
          let best = null, highest = 0;
          for (const [box, score] of scores) if (score > highest) [best, highest] = [box, score];
          if (!best) return null;
          const around = best.closest('article');
          if (around) best = around;
          const blocks = [];
          const add = (kind, text) => { if (text) blocks.push([kind, text]); };
          const visit = node => {
            for (const child of node.children) {
              if (child.matches(skipped) || (child.offsetParent === null && getComputedStyle(child).position !== 'fixed' && getComputedStyle(child).display !== 'contents')) continue;
              const name = child.localName;
              if (/^h[1-6]$/.test(name)) add(1, clean(child.textContent));
              else if (name === 'blockquote') add(2, clean(child.innerText));
              else if (name === 'pre') add(3, child.innerText.replace(/\s+$/, ''));
              else if (name === 'li') {
                const links = [...child.querySelectorAll('a')].reduce((sum, a) => sum + clean(a.textContent).length, 0);
                const text = clean(child.innerText);
                if (links < text.length * 0.7 || text.length > 120) add(4, text);
              }
              else if (name === 'p') add(0, clean(child.innerText));
              else if (name === 'table') for (const row of child.rows) add(0, [...row.cells].map(c => clean(c.innerText)).join(' | '));
              else if (!child.querySelector('p,h1,h2,h3,h4,h5,h6,li,pre,blockquote,table') && clean(child.innerText || '').length > 80) add(0, clean(child.innerText));
              else visit(child);
            }
          };
          visit(best);
          const meta = selector => document.querySelector(selector)?.content || '';
          const title = clean(meta('meta[property="og:title"]') || best.querySelector('h1')?.textContent || document.querySelector('h1')?.textContent || document.title);
          const byline = clean(meta('meta[name=author]') || document.querySelector('[rel=author],[itemprop=author]')?.textContent || '');
          if (blocks.length && blocks[0][0] === 1 && blocks[0][1] === title) blocks.shift();
          return { title, byline, blocks };
        })()
        """;

    public static async Task<Article?> ReadAsync(CoreWebView2 core)
    {
        using var document = JsonDocument.Parse(await core.ExecuteScriptAsync(Script));
        return Parse(document.RootElement);
    }

    internal static Article? Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("blocks", out var list) || list.ValueKind != JsonValueKind.Array) return null;
        var blocks = new List<ArticleBlock>();
        var length = 0;
        foreach (var entry in list.EnumerateArray().Take(MaxBlocks))
        {
            if (entry.ValueKind != JsonValueKind.Array || entry.GetArrayLength() != 2 || entry[0].ValueKind != JsonValueKind.Number || entry[1].ValueKind != JsonValueKind.String) return null;
            if (!entry[0].TryGetInt32(out var kind) || !Enum.IsDefined((ArticleBlockKind)kind)) return null;
            var text = Shorten(entry[1].GetString()!, MaxBlockLength);
            if ((length += text.Length) > MaxLength) break;
            blocks.Add(new((ArticleBlockKind)kind, text));
        }
        // A few words are not an article, and reading them apart from the page would leave out what matters.
        return length < 200 ? null : new Article(Read("title", 500), Read("byline", 200), blocks);

        string Read(string name, int limit) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? Shorten(value.GetString()!, limit) : "";
        static string Shorten(string text, int limit) => text.Length > limit ? text[..limit] : text;
    }
}

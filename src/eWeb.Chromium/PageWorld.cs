using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace eWeb.Chromium;

/// <summary>
/// Runs scripts of eWeb in the main frame of a page, in an isolated world. The page shares the document with them but
/// can neither see nor change their variables and functions.
/// </summary>
internal static class PageWorld
{
    private const string Name = "eWebTools";

    /// <param name="isUserAction">Lets the script do what Chromium allows only right after a click, for which the user must have asked eWeb.</param>
    /// <returns>The value of the expression as JSON, or null if it failed.</returns>
    public static async Task<JsonElement?> RunAsync(CoreWebView2 core, string expression, bool isUserAction = false)
    {
        using var tree = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.getFrameTree", "{}"));
        var frameId = tree.RootElement.GetProperty("frameTree").GetProperty("frame").GetProperty("id").GetString();
        using var world = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.createIsolatedWorld", JsonSerializer.Serialize(new { frameId, worldName = Name })));
        var contextId = world.RootElement.GetProperty("executionContextId").GetInt32();
        var request = JsonSerializer.Serialize(new { expression, contextId, awaitPromise = true, returnByValue = true, userGesture = isUserAction });
        using var reply = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", request));
        return !reply.RootElement.TryGetProperty("exceptionDetails", out _) && reply.RootElement.GetProperty("result").TryGetProperty("value", out var value) ? value.Clone() : null;
    }
}

internal static class PageScripts
{
    /// <summary>Moves the video that matters most into a small window, or back.</summary>
    public const string PictureInPicture = """
        (async () => {
          if (document.pictureInPictureElement) { await document.exitPictureInPicture(); return true; }
          const size = v => v.clientWidth * v.clientHeight;
          const video = [...document.querySelectorAll('video')].filter(v => v.readyState > 0 && !v.disablePictureInPicture).sort((a, b) => (a.paused - b.paused) || size(b) - size(a))[0];
          if (!video) return false;
          await video.requestPictureInPicture();
          return true;
        })()
        """;

    /// <summary>Lists the visible texts and remembers where they were.</summary>
    public const string CollectTexts = """
        (() => {
          globalThis.eWebTexts?.forEach(([node, text]) => { node.data = text; });
          const skipped = 'script,style,noscript,template,textarea,code,pre,kbd,samp,svg,math,[translate=no],.notranslate,[contenteditable=""],[contenteditable=true]';
          const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT, node =>
            /\p{L}/u.test(node.data) && !node.parentElement?.closest(skipped) && node.parentElement?.checkVisibility() ? NodeFilter.FILTER_ACCEPT : NodeFilter.FILTER_SKIP);
          const found = [];
          while (found.length < 5000 && walker.nextNode()) found.push([walker.currentNode, walker.currentNode.data]);
          globalThis.eWebTexts = found;
          return found.map(([, text]) => text.trim().slice(0, 5000));
        })()
        """;

    /// <summary>A function of the first position and the new texts. Spaces around a text stay, and a text that changed meanwhile is left alone.</summary>
    public const string ReplaceTexts = """
        ((first, texts) => {
          texts.forEach((text, i) => {
            const entry = globalThis.eWebTexts?.[first + i];
            if (entry && entry[0].data === entry[1]) entry[0].data = entry[1].match(/^\s*/)[0] + text + entry[1].match(/\s*$/)[0];
          });
        })
        """;

    public const string RestoreTexts = "globalThis.eWebTexts?.forEach(([node, text]) => { node.data = text; }); delete globalThis.eWebTexts";

    /// <summary>A function of the rules. Sheets made by a script work on pages that forbid foreign styles, and cannot import others.</summary>
    public const string ApplyCss = """
        (css => {
          const sheet = globalThis.eWebSheet ??= new CSSStyleSheet();
          sheet.replaceSync(css);
          if (!document.adoptedStyleSheets.includes(sheet)) document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
        })
        """;
}
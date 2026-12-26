using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace eWeb.Core;

/// <summary>
/// The bookmark file that every browser reads and writes. It looks like HTML but has rules of its own,
/// so it is read tag by tag.
/// </summary>
public static partial class BookmarkHtml
{
    private const int MaxDepth = 50;

    /// <summary>Reads what is recognisable and skips the rest. Addresses that could run script are left out.</summary>
    public static IReadOnlyList<BookmarkNode> Read(string html)
    {
        var root = new Folder("", null, false);
        var open = new Stack<Folder>([root]);
        Folder? pending = null;
        BookmarkNode? described = null;
        var position = 0;
        while (Tag().Match(html, position) is { Success: true } tag)
        {
            position = tag.Index + tag.Length;
            switch (tag.Groups["name"].Value.ToUpperInvariant())
            {
                case "H3":
                    pending = new Folder(ReadText("H3"), ReadTime(tag, "ADD_DATE"), Get(tag, "PERSONAL_TOOLBAR_FOLDER").Equals("true", StringComparison.OrdinalIgnoreCase));
                    described = null;
                    break;
                case "DL":
                    // Without a heading this is the list that holds everything.
                    // Folders that are nested absurdly deep are merged into the last one.
                    var parent = open.Peek();
                    if (pending is null || open.Count > MaxDepth) open.Push(parent);
                    else
                    {
                        parent.Folders.Add((parent.Items.Count, pending));
                        parent.Items.Add(null);
                        open.Push(pending);
                    }
                    pending = null;
                    described = null;
                    break;
                case "/DL":
                    if (open.Count > 1) open.Pop();
                    described = null;
                    break;
                case "A":
                    var address = Get(tag, "HREF").Trim();
                    var title = ReadText("A");
                    described = null;
                    if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "ftp" or "eweb")) break;
                    described = new BookmarkNode(title.Length > 0 ? title : uri.Host, uri.AbsoluteUri, "", ReadTime(tag, "ADD_DATE"), Get(tag, "TAGS").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), []);
                    open.Peek().Items.Add(described);
                    break;
                case "DD":
                    var end = html.IndexOf('<', position);
                    var text = WebUtility.HtmlDecode(html[position..(end < 0 ? html.Length : end)]).Trim();
                    if (described is not null && text.Length > 0) open.Peek().Items[^1] = described with { Description = text };
                    described = null;
                    break;
            }
        }
        return root.Build();

        string ReadText(string name)
        {
            var end = html.IndexOf("</" + name, position, StringComparison.OrdinalIgnoreCase);
            if (end < 0) return "";
            var text = WebUtility.HtmlDecode(AnyTag().Replace(html[position..end], "")).Trim();
            position = end;
            return text;
        }
    }

    public static string Write(IReadOnlyList<Bookmark> bar, IReadOnlyList<Bookmark> other, Func<long, IReadOnlyList<Bookmark>> getChildren)
    {
        var text = new StringBuilder("""
            <!DOCTYPE NETSCAPE-Bookmark-file-1>
            <!-- This is an automatically generated file. It will be read and overwritten. DO NOT EDIT! -->
            <META HTTP-EQUIV="Content-Type" CONTENT="text/html; charset=UTF-8">
            <TITLE>Bookmarks</TITLE>
            <H1>Bookmarks</H1>
            <DL><p>

            """.ReplaceLineEndings("\n"));
        text.Append("    <DT><H3 PERSONAL_TOOLBAR_FOLDER=\"true\">Bookmarks bar</H3>\n    <DL><p>\n");
        Append(bar, 2);
        text.Append("    </DL><p>\n");
        Append(other, 1);
        return text.Append("</DL><p>\n").ToString();

        void Append(IReadOnlyList<Bookmark> items, int depth)
        {
            var indent = new string(' ', depth * 4);
            foreach (var item in items)
            {
                var added = item.AddedAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
                if (item.IsFolder)
                {
                    text.Append(CultureInfo.InvariantCulture, $"{indent}<DT><H3 ADD_DATE=\"{added}\">{WebUtility.HtmlEncode(item.Title)}</H3>\n{indent}<DL><p>\n");
                    Append(getChildren(item.Id), depth + 1);
                    text.Append(CultureInfo.InvariantCulture, $"{indent}</DL><p>\n");
                    continue;
                }
                var tags = item.Tags.Count > 0 ? $" TAGS=\"{WebUtility.HtmlEncode(string.Join(',', item.Tags))}\"" : "";
                text.Append(CultureInfo.InvariantCulture, $"{indent}<DT><A HREF=\"{WebUtility.HtmlEncode(item.Address)}\" ADD_DATE=\"{added}\"{tags}>{WebUtility.HtmlEncode(item.Title)}</A>\n");
                if (item.Description.Length > 0) text.Append(CultureInfo.InvariantCulture, $"{indent}<DD>{WebUtility.HtmlEncode(item.Description.ReplaceLineEndings(" "))}\n");
            }
        }
    }

    private static string Get(Match tag, string attribute) =>
        Attribute().Matches(tag.Groups["rest"].Value).FirstOrDefault(m => m.Groups["key"].Value.Equals(attribute, StringComparison.OrdinalIgnoreCase)) is { } found
            ? WebUtility.HtmlDecode(found.Groups["quoted"].Success ? found.Groups["quoted"].Value : found.Groups["plain"].Value) : "";

    private static DateTimeOffset? ReadTime(Match tag, string attribute) =>
        long.TryParse(Get(tag, attribute), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds is > 0 and < 32_503_680_000 ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;

    [GeneratedRegex("""<(?<name>/?[a-zA-Z][a-zA-Z0-9]*)(?<rest>(?:[^>"]|"[^"]*")*)>""", RegexOptions.NonBacktracking)]
    private static partial Regex Tag();

    [GeneratedRegex("""(?<key>[a-zA-Z_]+)\s*=\s*(?:"(?<quoted>[^"]*)"|(?<plain>[^\s">]+))""", RegexOptions.NonBacktracking)]
    private static partial Regex Attribute();

    [GeneratedRegex("<[^>]*>", RegexOptions.NonBacktracking)]
    private static partial Regex AnyTag();

    /// <summary>A folder while it is being read. An empty place in <see cref="Items"/> belongs to the folder noted for it.</summary>
    private sealed record Folder(string Title, DateTimeOffset? AddedAt, bool IsBar)
    {
        public List<BookmarkNode?> Items { get; } = [];
        public List<(int Place, Folder Folder)> Folders { get; } = [];

        public IReadOnlyList<BookmarkNode> Build()
        {
            foreach (var (place, folder) in Folders) Items[place] = new BookmarkNode(folder.Title, null, "", folder.AddedAt, [], folder.Build()) { IsBar = folder.IsBar };
            return [.. Items.OfType<BookmarkNode>()];
        }
    }
}

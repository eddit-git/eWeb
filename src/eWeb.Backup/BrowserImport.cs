using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using eWeb.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace eWeb.Backup;

[Flags]
public enum ImportParts { None = 0, Bookmarks = 1, History = 2, SearchEngines = 4, Settings = 8 }

/// <summary>A profile of another browser on this PC.</summary>
/// <param name="Name">As its browser shows it.</param>
public sealed record ForeignProfile(string Browser, string Name, string Folder, bool IsFirefox);

/// <param name="Settings">The names of the settings that were taken over.</param>
/// <param name="Problems">What could not be read, for the user.</param>
public sealed record ImportResult(int Bookmarks, int Visits, int SearchEngines, IReadOnlyList<string> Settings, IReadOnlyList<string> Problems);

/// <summary>
/// Reads what other browsers keep openly in their profiles. Passwords and cookies are encrypted for those browsers,
/// and eWeb does not try to get around that: passwords come from the file that the other browser exports.
/// </summary>
public interface IBrowserImport
{
    Task<IReadOnlyList<ForeignProfile>> FindAsync();

    /// <summary>Adds to what is here. Nothing is replaced except the settings, and repeating it adds nothing twice.</summary>
    Task<ImportResult> ImportAsync(ForeignProfile profile, ImportParts parts);
}

public sealed partial class BrowserImport(ProfilePaths paths, IBookmarkService bookmarks, IHistoryService history, ISearchEngineStore engines, ISettingsService settings, ILogger<BrowserImport> logger) : IBrowserImport
{
    private const int MaxVisits = 200_000;

    internal string LocalData { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    internal string RoamingData { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    private static readonly (string Name, string Folder)[] ChromiumBrowsers =
    [
        ("Google Chrome", @"Google\Chrome\User Data"), ("Microsoft Edge", @"Microsoft\Edge\User Data"),
        ("Brave", @"BraveSoftware\Brave-Browser\User Data"), ("Vivaldi", @"Vivaldi\User Data"),
    ];

    public Task<IReadOnlyList<ForeignProfile>> FindAsync() => Task.Run<IReadOnlyList<ForeignProfile>>(() =>
    {
        List<ForeignProfile> result = [];
        foreach (var (name, folder) in ChromiumBrowsers)
        {
            var root = Path.Combine(LocalData, folder);
            if (!Directory.Exists(root)) continue;
            var names = ReadProfileNames(Path.Combine(root, "Local State"));
            foreach (var profile in Directory.EnumerateDirectories(root).Where(d => Path.GetFileName(d) is "Default" || Path.GetFileName(d).StartsWith("Profile ", StringComparison.Ordinal)).Where(d => File.Exists(Path.Combine(d, "Preferences"))))
                result.Add(new(name, names.GetValueOrDefault(Path.GetFileName(profile), Path.GetFileName(profile)), profile, false));
        }
        result.AddRange(FindFirefox());
        return result;
    });

    public async Task<ImportResult> ImportAsync(ForeignProfile profile, ImportParts parts)
    {
        var copies = Path.Combine(paths.Root, $"import-{Guid.NewGuid():N}");
        Directory.CreateDirectory(copies);
        List<string> problems = [], changed = [];
        var (bookmarkCount, visitCount, engineCount) = (0, 0, 0);
        try
        {
            if (parts.HasFlag(ImportParts.Bookmarks)) await TryAsync("bookmarks", async () => bookmarkCount = await AddBookmarksAsync(profile, await Task.Run(() => profile.IsFirefox ? ReadFirefoxBookmarks(Copy(profile, "places.sqlite", copies)) : ReadChromiumBookmarks(profile))));
            if (parts.HasFlag(ImportParts.History)) await TryAsync("history", async () => visitCount = await history.ImportAsync(await Task.Run(() => profile.IsFirefox ? ReadFirefoxHistory(Copy(profile, "places.sqlite", copies)) : ReadChromiumHistory(Copy(profile, "History", copies)))));
            if (parts.HasFlag(ImportParts.SearchEngines) && !profile.IsFirefox) await TryAsync("search engines", async () => engineCount = await AddEnginesAsync(await Task.Run(() => ReadChromiumEngines(Copy(profile, "Web Data", copies)))));
            if (parts.HasFlag(ImportParts.Settings)) await TryAsync("settings", async () => changed = TakeSettings(await Task.Run(() => profile.IsFirefox ? ReadFirefoxSettings(profile) : ReadChromiumSettings(profile))));
        }
        finally
        {
            try { Directory.Delete(copies, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning("Copies made for an import are still in use"); }
        }
        return new(bookmarkCount, visitCount, engineCount, changed, problems);

        // One damaged file must not stop the others.
        async Task TryAsync(string what, Func<Task> action)
        {
            try { await action(); }
            catch (FileNotFoundException) { problems.Add($"This profile has no {what}."); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException or JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
            {
                logger.LogWarning("The {What} of another browser could not be read: {Reason}", what, ex.GetType().Name);
                problems.Add(ex is IOException ? $"The {what} are in use. Close {profile.Browser} and try again." : $"The {what} could not be read.");
            }
        }
    }

    private async Task<int> AddBookmarksAsync(ForeignProfile profile, IReadOnlyList<BookmarkNode> nodes)
    {
        // The first bookmarks may go where the other browser had them.
        if (bookmarks.All.All(b => b.IsFixed))
            return await bookmarks.ImportAsync(Keep(nodes.Where(n => n.IsBar).SelectMany(n => n.Children)), Bookmark.BarId) + await bookmarks.ImportAsync(Keep(nodes.Where(n => !n.IsBar)), Bookmark.OtherId);
        var missing = Keep(nodes);
        return missing.Count == 0 ? 0 : await bookmarks.ImportAsync([new($"From {profile.Browser}", null, "", null, [], missing)], Bookmark.OtherId);

        List<BookmarkNode> Keep(IEnumerable<BookmarkNode> from) =>
        [
            .. from.Select(n => n.IsFolder ? n with { Children = Keep(n.Children) } : n)
                .Where(n => n.IsFolder ? n.Children.Count > 0 : Uri.TryCreate(n.Address, UriKind.Absolute, out var address) && address.Scheme is "http" or "https" && bookmarks.Find(address) is null),
        ];
    }

    private async Task<int> AddEnginesAsync(IReadOnlyList<(string Name, string Keyword, string Url)> found)
    {
        var count = 0;
        foreach (var (name, keyword, url) in found.Where(e => !engines.All.Any(own => own.SearchUrl == e.Url)))
            if (await engines.AddAsync(name, keyword, url) is null) count++;
        return count;
    }

    private sealed record ForeignSettings(string? HomePage, StartupMode? Startup, string? DownloadFolder, bool? ShowsBookmarkBar, string? SearchAddress);

    private List<string> TakeSettings(ForeignSettings found)
    {
        List<string> changed = [];
        if (found.HomePage is { } page && Uri.TryCreate(page, UriKind.Absolute, out var home) && home.Scheme is "http" or "https") Take(BrowserSettings.HomePage, page);
        if (found.Startup is { } startup && (startup != StartupMode.HomePage || settings.Get(BrowserSettings.HomePage).Length > 0)) Take(BrowserSettings.StartupMode, startup);
        if (found.DownloadFolder is { } folder && Path.IsPathFullyQualified(folder) && Directory.Exists(folder)) Take(BrowserSettings.DownloadFolder, folder);
        if (found.ShowsBookmarkBar is { } shows) Take(BrowserSettings.BookmarkBar, shows ? BookmarkBarMode.Always : BookmarkBarMode.NewTabOnly);
        if (found.SearchAddress is { } search && engines.All.FirstOrDefault(e => HostOf(e.SearchUrl) is { } host && host == HostOf(search)) is { } engine) Take(BrowserSettings.DefaultSearchEngine, engine.Id);
        return changed;

        void Take<T>(Setting<T> setting, T value) where T : notnull
        {
            if (settings.Get(setting).Equals(value) || setting.Normalize(value) is null) return;
            settings.Set(setting, value);
            changed.Add(setting.Title);
        }

        static string? HostOf(string address) => Uri.TryCreate(address.Replace("{google:baseURL}", "https://www.google.com/", StringComparison.Ordinal).Replace("{", "", StringComparison.Ordinal).Replace("}", "", StringComparison.Ordinal), UriKind.Absolute, out var uri) && uri.Host.Length > 0
            ? uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host : null;
    }

    // The other browser may be running, so eWeb only reads copies.
    private static string Copy(ForeignProfile profile, string name, string target)
    {
        var copy = Path.Combine(target, name);
        if (File.Exists(copy)) return copy;
        foreach (var suffix in new[] { "", "-wal" })
        {
            var file = Path.Combine(profile.Folder, name + suffix);
            if (suffix.Length > 0 && !File.Exists(file)) continue;
            using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var destination = File.Create(copy + suffix);
            source.CopyTo(destination);
        }
        return copy;
    }

    private static string ReadText(string path)
    {
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return reader.ReadToEnd();
    }

    private static T Read<T>(string file, Func<SqliteConnection, T> read)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        connection.Open();
        return read(connection);
    }

    private static Dictionary<string, string> ReadProfileNames(string file)
    {
        try
        {
            using var json = JsonDocument.Parse(ReadText(file));
            return Find(json.RootElement, "profile", "info_cache") is { ValueKind: JsonValueKind.Object } list
                ? list.EnumerateObject().Where(p => Text(Find(p.Value, "name")) is { Length: > 0 }).ToDictionary(p => p.Name, p => Text(Find(p.Value, "name"))!) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    // Microseconds since 1601.
    private static DateTimeOffset? FromChromium(long time) => time > 0 && time / 1000 < 253_402_300_799_999 ? new DateTimeOffset(1601, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMilliseconds(time / 1000) : null;

    // Microseconds since 1970.
    private static DateTimeOffset? FromFirefox(long? time) => time is > 0 && time / 1000 < 253_402_300_799_999 ? DateTimeOffset.FromUnixTimeMilliseconds(time.Value / 1000) : null;

    private static List<BookmarkNode> ReadChromiumBookmarks(ForeignProfile profile)
    {
        using var json = JsonDocument.Parse(ReadText(Path.Combine(profile.Folder, "Bookmarks")), new JsonDocumentOptions { MaxDepth = 512 });
        return Find(json.RootElement, "roots") is not { ValueKind: JsonValueKind.Object } roots ? []
            : [.. roots.EnumerateObject().Where(r => r.Value.ValueKind == JsonValueKind.Object).Select(r => Convert(r.Value) is { } node ? node with { IsBar = r.Name == "bookmark_bar" } : null).OfType<BookmarkNode>()];

        static BookmarkNode? Convert(JsonElement item)
        {
            var added = long.TryParse(Text(Find(item, "date_added")), CultureInfo.InvariantCulture, out var time) ? FromChromium(time) : null;
            var name = Text(Find(item, "name")) ?? "";
            if (Find(item, "children") is { ValueKind: JsonValueKind.Array } children) return new(name, null, "", added, [], [.. children.EnumerateArray().Select(Convert).OfType<BookmarkNode>()]);
            return Text(Find(item, "url")) is { } address ? new(name, address, "", added, [], []) : null;
        }
    }

    private static List<ImportedVisit> ReadChromiumHistory(string file) => Read(file, c => c.Query<(string Url, string Title, long Time)>(
        // Frames inside a page have the types 3 and 4. Only the last page of a redirection was really seen.
        "SELECT u.url, COALESCE(u.title, ''), v.visit_time FROM visits v JOIN urls u ON u.id = v.url WHERE u.hidden = 0 AND (v.transition & 255) NOT IN (3, 4) AND (v.transition & 536870912) <> 0 ORDER BY v.visit_time DESC LIMIT @MaxVisits", new { MaxVisits })
        .Select(r => ToVisit(r.Url, r.Title, FromChromium(r.Time))).OfType<ImportedVisit>().ToList());

    private static List<(string, string, string)> ReadChromiumEngines(string file) => Read(file, c => c.Query<(string Name, string Keyword, string Url)>("SELECT short_name, keyword, url FROM keywords WHERE prepopulate_id = 0")
        .Where(e => e.Url.Contains("{searchTerms}", StringComparison.Ordinal)).Select(e => (e.Name, e.Keyword, Url: e.Url.Replace("{searchTerms}", "{query}", StringComparison.Ordinal).Replace("{inputEncoding}", "UTF-8", StringComparison.Ordinal)))
        // Other placeholders only mean something to the browser that made them.
        .Where(e => !e.Url.Replace("{query}", "", StringComparison.Ordinal).Contains('{')).ToList());

    private static ForeignSettings ReadChromiumSettings(ForeignProfile profile)
    {
        var files = new List<JsonDocument>();
        try
        {
            // Chromium signs some settings against changes by other programs and keeps those in the second file.
            foreach (var name in new[] { "Preferences", "Secure Preferences" })
                if (Path.Combine(profile.Folder, name) is var file && File.Exists(file)) files.Add(JsonDocument.Parse(ReadText(file)));
            if (files.Count == 0) throw new FileNotFoundException();
            JsonElement? Get(params string[] path) => files.Select(f => Find(f.RootElement, path)).FirstOrDefault(v => v is not null);
            return new(
                Get("homepage_is_newtabpage") is { ValueKind: JsonValueKind.True } ? null : Text(Get("homepage")),
                Get("session", "restore_on_startup") is { ValueKind: JsonValueKind.Number } mode ? mode.GetInt32() switch { 1 => StartupMode.RestoreSession, 5 => StartupMode.NewTab, _ => null } : null,
                Text(Get("download", "default_directory")),
                Get("bookmark_bar", "show_on_all_tabs") is { ValueKind: JsonValueKind.True or JsonValueKind.False } bar ? bar.GetBoolean() : null,
                Text(Get("default_search_provider_data", "template_url_data", "url")));
        }
        finally { files.ForEach(f => f.Dispose()); }
    }

    private List<ForeignProfile> FindFirefox()
    {
        var root = Path.Combine(RoamingData, @"Mozilla\Firefox");
        try
        {
            if (!File.Exists(Path.Combine(root, "profiles.ini"))) return [];
            List<ForeignProfile> result = [];
            Dictionary<string, string> section = [];
            foreach (var line in ReadText(Path.Combine(root, "profiles.ini")).Split('\n').Select(l => l.Trim()).Append("["))
            {
                if (line.StartsWith('['))
                {
                    if (section.TryGetValue("Path", out var path) && section.TryGetValue("Name", out var name))
                    {
                        var folder = section.GetValueOrDefault("IsRelative") == "0" ? path : Path.GetFullPath(Path.Combine(root, path));
                        if (File.Exists(Path.Combine(folder, "places.sqlite"))) result.Add(new("Firefox", name, folder, true));
                    }
                    section = [];
                }
                else if (line.IndexOf('=') is > 0 and var at) section[line[..at]] = line[(at + 1)..];
            }
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return []; }
    }

    private static List<BookmarkNode> ReadFirefoxBookmarks(string file) => Read(file, c =>
    {
        var rows = c.Query<(long Id, long Type, long Parent, string? Title, long? Added, string Guid, string? Url)>(
            "SELECT b.id, b.type, COALESCE(b.parent, 0), b.title, b.dateAdded, b.guid, p.url FROM moz_bookmarks b LEFT JOIN moz_places p ON p.id = b.fk ORDER BY b.parent, b.position").ToList();
        var children = rows.ToLookup(r => r.Parent);
        // Every tag is a folder of its own that points to the same pages.
        var tags = rows.Where(r => r.Guid == "tags________").SelectMany(t => children[t.Id]).SelectMany(t => children[t.Id].Select(b => (b.Url, Tag: t.Title ?? ""))).Where(t => t.Tag.Length > 0).ToLookup(t => t.Url, t => t.Tag);
        return rows.Where(r => r.Guid is "toolbar_____" or "menu________" or "unfiled_____" or "mobile______").Select(root => Folder(root.Id, root.Guid switch { "menu________" => "Bookmarks menu", "mobile______" => "Mobile bookmarks", "toolbar_____" => "Bookmarks toolbar", _ => "Other bookmarks" }, root.Added, 0) with { IsBar = root.Guid == "toolbar_____" }).ToList();

        BookmarkNode Folder(long id, string title, long? added, int depth) => new(title, null, "", FromFirefox(added), [], depth > 100 ? [] :
        [
            .. children[id].Where(r => r.Type is 1 or 2).Select(r => r.Type == 2 ? Folder(r.Id, r.Title ?? "", r.Added, depth + 1)
                : r.Url is { } address ? new BookmarkNode(r.Title ?? address, address, "", FromFirefox(r.Added), [.. tags[address].Distinct()], []) : null).OfType<BookmarkNode>(),
        ]);
    });

    private static List<ImportedVisit> ReadFirefoxHistory(string file) => Read(file, c => c.Query<(string Url, string Title, long Time)>(
        // The types 4 and 8 are files and frames inside a page.
        "SELECT p.url, COALESCE(p.title, ''), v.visit_date FROM moz_historyvisits v JOIN moz_places p ON p.id = v.place_id WHERE p.hidden = 0 AND v.visit_type NOT IN (4, 8) ORDER BY v.visit_date DESC LIMIT @MaxVisits", new { MaxVisits })
        .Select(r => ToVisit(r.Url, r.Title, FromFirefox(r.Time))).OfType<ImportedVisit>().ToList());

    private static ForeignSettings ReadFirefoxSettings(ForeignProfile profile)
    {
        var values = FirefoxPreference().Matches(ReadText(Path.Combine(profile.Folder, "prefs.js"))).ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
        string? Text(string name) => values.TryGetValue(name, out var value) && value.StartsWith('"') ? JsonSerializer.Deserialize<string>(value) : null;
        return new(Text("browser.startup.homepage"), values.GetValueOrDefault("browser.startup.page") switch { "3" => StartupMode.RestoreSession, "0" => StartupMode.NewTab, _ => null },
            values.GetValueOrDefault("browser.download.folderList") == "2" ? Text("browser.download.dir") : null,
            Text("browser.toolbars.bookmarks.visibility") switch { "always" => true, "newtab" => false, _ => null }, null);
    }

    private static ImportedVisit? ToVisit(string address, string title, DateTimeOffset? time) => time is { } moment && Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? new(uri, title, moment) : null;

    private static JsonElement? Find(JsonElement element, params string[] path)
    {
        foreach (var name in path)
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out element)) return null;
        return element;
    }

    private static string? Text(JsonElement? element) => element is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;

    [GeneratedRegex("""^user_pref\("([^"]+)", (.*)\);\r?$""", RegexOptions.Multiline)]
    private static partial Regex FirefoxPreference();
}
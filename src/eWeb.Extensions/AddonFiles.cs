using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using eWeb.Core;

namespace eWeb.Extensions;

/// <summary>Reads and unpacks add-ons. Everything in them is untrusted.</summary>
internal static class AddonFiles
{
    public const int MaxBytes = 100 * 1024 * 1024;
    private const long MaxUnpackedBytes = 250L * 1024 * 1024;
    private const int MaxFiles = 25_000;

    /// <summary>Rights that matter to the person installing, in the order of how much they matter.</summary>
    private static readonly (string Name, string Text)[] Rights =
    [
        ("debugger", "Control every page completely"),
        ("nativeMessaging", "Exchange data with programs on this PC"),
        ("proxy", "Change which server your traffic goes through"),
        ("management", "Manage your other add-ons"),
        ("privacy", "Change privacy settings"),
        ("contentSettings", "Change what websites may do"),
        ("cookies", "Read and change cookies of the sites it has access to"),
        ("history", "Read and change your browsing history in the engine"),
        ("bookmarks", "Read and change bookmarks in the engine"),
        ("webRequest", "Watch the requests of the sites it has access to"),
        ("declarativeNetRequest", "Block requests"),
        ("clipboardRead", "Read what you copy"),
        ("geolocation", "Find out where you are"),
        ("desktopCapture", "Record your screen"),
        ("tabCapture", "Record the content of tabs"),
        ("pageCapture", "Save whole pages"),
        ("downloads", "Manage downloads"),
        ("tabs", "See the addresses and titles of open tabs"),
        ("webNavigation", "See the addresses you visit"),
        ("topSites", "See the sites you visit most"),
        ("scripting", "Run scripts on the sites it has access to"),
        ("userScripts", "Run scripts on the sites it has access to"),
        ("notifications", "Show notifications"),
    ];

    /// <exception cref="AddonException">There is no usable manifest.</exception>
    public static AddonManifest ReadManifest(string folder)
    {
        var path = Path.Combine(folder, "manifest.json");
        if (!File.Exists(path)) throw new AddonException("This is not an add-on, because it has no manifest.json.");
        if (new FileInfo(path).Length > 1_000_000) throw new AddonException("The manifest of this add-on is too large.");
        try
        {
            // Chromium allows comments in manifests.
            using var json = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var root = json.RootElement;
            if (!root.TryGetProperty("manifest_version", out var format) || format.ValueKind != JsonValueKind.Number || format.GetInt32() != 3)
                throw new AddonException("This add-on uses an old format. Chromium only accepts add-ons of Manifest V3.");
            if (root.TryGetProperty("theme", out _)) throw new AddonException("This is a theme for Chrome. eWeb has themes of its own and cannot use it.");
            var messages = new Messages(folder, Text(root, "default_locale"));
            var name = messages.Resolve(Text(root, "name"));
            var version = Text(root, "version");
            if (name.Length == 0 || !System.Version.TryParse(version.Contains('.') ? version : version + ".0", out _)) throw new AddonException("The manifest of this add-on has no valid name or version.");
            var action = root.TryGetProperty("action", out var a) && a.ValueKind == JsonValueKind.Object ? a : default;
            var options = root.TryGetProperty("options_ui", out var o) && o.ValueKind == JsonValueKind.Object ? Text(o, "page") : Text(root, "options_page");
            var author = root.TryGetProperty("author", out var who) ? who.ValueKind == JsonValueKind.Object ? Text(who, "email") : Text(root, "author") : "";
            return new(Shorten(name, 80), version, Shorten(messages.Resolve(Text(root, "description")), 300), Shorten(author, 80), ReadRights(root), FindIcon(folder, root), action.ValueKind == JsonValueKind.Object ? Text(action, "default_popup") : "", options);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { throw new AddonException("The manifest of this add-on is damaged.", ex); }
    }

    /// <summary>Unpacks a ZIP or CRX file into a new folder.</summary>
    /// <exception cref="AddonException">It is damaged, too large or tries to write elsewhere.</exception>
    public static void Unpack(byte[] file, string target)
    {
        var start = 0;
        // A CRX file is a ZIP file behind a signature.
        if (file.AsSpan().StartsWith("Cr24"u8))
        {
            if (file.Length < 12 || BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4)) != 3) throw new AddonException("This CRX file has an unknown format.");
            var length = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(8));
            if (length > file.Length - 12) throw new AddonException("This CRX file is damaged.");
            start = 12 + (int)length;
        }
        var root = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
        try
        {
            using var zip = new ZipArchive(new MemoryStream(file, start, file.Length - start, writable: false), ZipArchiveMode.Read);
            if (zip.Entries.Count > MaxFiles) throw new AddonException("This add-on has too many files.");
            // People often pack the folder rather than what is in it.
            var manifest = zip.Entries.Where(e => e.Name == "manifest.json").MinBy(e => e.FullName.Length) ?? throw new AddonException("This is not an add-on, because it has no manifest.json.");
            var prefix = manifest.FullName[..^"manifest.json".Length];
            var left = MaxUnpackedBytes;
            foreach (var entry in zip.Entries)
            {
                if (!entry.FullName.StartsWith(prefix, StringComparison.Ordinal) || entry.FullName.EndsWith('/')) continue;
                var name = entry.FullName[prefix.Length..];
                // Chromium refuses folders with names of its own, such as the signatures of its store.
                if (name.StartsWith("_metadata/", StringComparison.Ordinal)) continue;
                var path = Path.GetFullPath(Path.Combine(root, name));
                if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase) || name.AsSpan().ContainsAny(":*?\"<>|")) throw new AddonException("This add-on contains files with forbidden names.");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var source = entry.Open();
                using var copy = new FileStream(path, FileMode.CreateNew);
                // The sizes written in a ZIP file can lie.
                var buffer = new byte[81920];
                for (int read; (read = source.Read(buffer)) > 0;)
                {
                    if ((left -= read) < 0) throw new AddonException("This add-on is too large.");
                    copy.Write(buffer, 0, read);
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException or ArgumentException) { throw new AddonException("This add-on file is damaged.", ex); }
    }

    /// <summary>Makes a folder the same as another one. Chromium may be reading the old files, so the folder itself stays.</summary>
    public static void Copy(string source, string target)
    {
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var path = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(file, path, overwrite: true);
        }
        foreach (var file in Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories).ToList())
            if (!File.Exists(Path.Combine(source, Path.GetRelativePath(target, file)))) File.Delete(file);
    }

    public static bool IsNewer(string version, string than) => Parse(version) > Parse(than);

    private static Version Parse(string version) => Version.TryParse(version.Contains('.') ? version : version + ".0", out var parsed) ? new(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build), Math.Max(0, parsed.Revision)) : new();

    private static IReadOnlyList<string> ReadRights(JsonElement root)
    {
        var result = new List<string>();
        var hosts = Strings(root, "host_permissions").ToList();
        if (root.TryGetProperty("content_scripts", out var scripts) && scripts.ValueKind == JsonValueKind.Array)
            foreach (var script in scripts.EnumerateArray()) hosts.AddRange(Strings(script, "matches"));
        if (hosts.Any(IsEverywhere)) result.Add("Read and change everything on all websites");
        else if (hosts.Count > 0)
        {
            var sites = hosts.Select(h => h.Split("://", 2)[^1].Split('/')[0]).Distinct().ToList();
            result.Add($"Read and change everything on {string.Join(", ", sites.Take(5))}{(sites.Count > 5 ? $" and {sites.Count - 5} more sites" : "")}");
        }
        var asked = Strings(root, "permissions").ToHashSet();
        result.AddRange(Rights.Where(r => asked.Any(p => p == r.Name || p.StartsWith(r.Name + "With", StringComparison.Ordinal))).Select(r => r.Text).Distinct());
        if (Strings(root, "optional_permissions").Any() || Strings(root, "optional_host_permissions").Any()) result.Add("Ask for more rights later");
        return result;
    }

    private static bool IsEverywhere(string pattern) => pattern == "<all_urls>" || pattern.Split("://", 2)[^1].Split('/')[0] is "*" or "*.*";

    private static string FindIcon(string folder, JsonElement root)
    {
        if (!root.TryGetProperty("icons", out var icons) || icons.ValueKind != JsonValueKind.Object) return "";
        // Prefer the highest-resolution icon so toolbar buttons stay crisp on HiDPI displays.
        var best = icons.EnumerateObject().Where(i => i.Value.ValueKind == JsonValueKind.String && int.TryParse(i.Name, out _)).OrderByDescending(i => int.Parse(i.Name, System.Globalization.CultureInfo.InvariantCulture)).Select(i => i.Value.GetString()!).FirstOrDefault() ?? "";
        var path = Path.GetFullPath(Path.Combine(folder, best.TrimStart('/', '\\')));
        return best.Length > 0 && path.StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && File.Exists(path) ? Path.GetRelativePath(folder, path) : "";
    }

    private static IEnumerable<string> Strings(JsonElement owner, string name) =>
        owner.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()!).ToList() : [];

    private static string Text(JsonElement owner, string name) => owner.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "";

    private static string Shorten(string text, int length)
    {
        text = string.Concat(text.Where(c => !char.IsControl(c)));
        return text.Length > length ? text[..length] + "…" : text;
    }

    /// <summary>Translated names are written as __MSG_key__ and kept in a file per language.</summary>
    private sealed class Messages(string folder, string locale)
    {
        public string Resolve(string text)
        {
            if (!text.StartsWith("__MSG_", StringComparison.Ordinal) || !text.EndsWith("__", StringComparison.Ordinal) || text.Length < 9) return text;
            var key = text[6..^2];
            foreach (var language in new[] { "en", "en_US", locale })
            {
                if (language.Length == 0 || !language.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')) continue;
                var path = Path.Combine(folder, "_locales", language, "messages.json");
                if (!File.Exists(path)) continue;
                using var json = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                foreach (var message in json.RootElement.EnumerateObject())
                    if (message.Name.Equals(key, StringComparison.OrdinalIgnoreCase)) return Text(message.Value, "message");
            }
            return key;
        }
    }
}

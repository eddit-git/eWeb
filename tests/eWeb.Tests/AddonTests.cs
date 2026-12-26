using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using eWeb.Core;
using eWeb.Extensions;
using eWeb.Storage;
using eWeb.UI.Pages;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace eWeb.Tests;

public sealed class AddonFilesTests : IDisposable
{
    private const string Minimal = """{"manifest_version":3,"name":"Test","version":"1.2"}""";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "eweb-addon-" + Guid.NewGuid().ToString("N"));

    public AddonFilesTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    internal static byte[] Zip(params (string Name, string Text)[] files)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in files)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }
        return stream.ToArray();
    }

    private AddonManifest Read(string manifest)
    {
        File.WriteAllText(Path.Combine(_folder, "manifest.json"), manifest);
        return AddonFiles.ReadManifest(_folder);
    }

    [Fact]
    public void Manifest_is_read_with_translated_texts_and_comments()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "_locales", "pl"));
        File.WriteAllText(Path.Combine(_folder, "_locales", "pl", "messages.json"), """{"appName":{"message":"Nazwa"}}""");
        File.WriteAllText(Path.Combine(_folder, "64.png"), "");
        var manifest = Read("""
            {
              // Chromium allows this
              "manifest_version": 3, "name": "__MSG_AppName__", "version": "2.0.1", "description": "About", "author": {"email": "a@example.com"}, "default_locale": "pl",
              "icons": {"16": "16.png", "64": "64.png"}, "action": {"default_popup": "popup.html"}, "options_ui": {"page": "options.html"},
            }
            """);
        Assert.Equal(("Nazwa", "2.0.1", "About", "a@example.com", "64.png", "popup.html", "options.html"), (manifest.Name, manifest.Version, manifest.Description, manifest.Author, manifest.IconFile, manifest.PopupPage, manifest.OptionsPage));
        Assert.Empty(manifest.Rights);
    }

    [Theory]
    [InlineData("""{"manifest_version":2,"name":"Old","version":"1"}""", "Manifest V3")]
    [InlineData("""{"name":"Old","version":"1"}""", "Manifest V3")]
    [InlineData("""{"manifest_version":3,"version":"1"}""", "name or version")]
    [InlineData("""{"manifest_version":3,"name":"A","version":"new"}""", "name or version")]
    [InlineData("""{"manifest_version":3,"name":"A","version":"1","theme":{}}""", "theme")]
    [InlineData("""{"manifest_version":3.5,"name":"A","version":"1"}""", "damaged")]
    [InlineData("[]", "damaged")]
    [InlineData("nonsense", "damaged")]
    public void Unusable_manifests_are_refused_with_a_reason(string manifest, string reason) =>
        Assert.Contains(reason, Assert.Throws<AddonException>(() => Read(manifest)).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("""  "host_permissions":["<all_urls>"]  """, "Read and change everything on all websites")]
    [InlineData("""  "host_permissions":["*://*/*"]  """, "Read and change everything on all websites")]
    [InlineData("""  "content_scripts":[{"matches":["https://*/*"]}]  """, "Read and change everything on all websites")]
    [InlineData("""  "host_permissions":["https://*.example.com/*","http://test.org/a"]  """, "Read and change everything on *.example.com, test.org")]
    [InlineData("""  "permissions":["storage","cookies","declarativeNetRequestWithHostAccess"]  """, "Read and change cookies of the sites it has access to|Block requests")]
    [InlineData("""  "optional_permissions":["tabs"]  """, "Ask for more rights later")]
    public void Rights_are_put_into_words(string part, string expected) =>
        Assert.Equal(expected.Split('|'), Read($$"""{"manifest_version":3,"name":"A","version":"1",{{part}}}""").Rights);

    [Fact]
    public void Icon_outside_the_addon_is_ignored() => Assert.Equal("", Read("""{"manifest_version":3,"name":"A","version":"1","icons":{"64":"../../../Windows/win.ini"}}""").IconFile);

    [Fact]
    public void Packed_folders_and_signatures_are_unpacked_to_the_top()
    {
        var target = Path.Combine(_folder, "out");
        AddonFiles.Unpack(Zip(("my-addon/manifest.json", Minimal), ("my-addon/js/a.js", "1"), ("my-addon/_metadata/verified_contents.json", "x"), ("readme.txt", "x")), target);
        Assert.Equal(["js\\a.js", "manifest.json"], Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(target, f)).Order());
    }

    [Fact]
    public void Crx_files_are_unpacked()
    {
        var header = new byte[12 + 7];
        "Cr24"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), 7);
        AddonFiles.Unpack([.. header, .. Zip(("manifest.json", Minimal))], Path.Combine(_folder, "out"));
        Assert.Equal("Test", AddonFiles.ReadManifest(Path.Combine(_folder, "out")).Name);

        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), uint.MaxValue);
        Assert.Throws<AddonException>(() => AddonFiles.Unpack(header, Path.Combine(_folder, "out2")));
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("a/../../outside.txt")]
    [InlineData("C:/outside.txt")]
    [InlineData("a.txt:stream")]
    public void Files_cannot_be_written_elsewhere(string name)
    {
        Assert.Throws<AddonException>(() => AddonFiles.Unpack(Zip(("manifest.json", Minimal), (name, "x")), Path.Combine(_folder, "out")));
        Assert.False(File.Exists(Path.Combine(_folder, "outside.txt")));
    }

    [Fact]
    public void Unpacking_stops_at_the_size_limit()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var entry = zip.CreateEntry("manifest.json").Open()) entry.Write(Encoding.UTF8.GetBytes(Minimal));
            using var bomb = zip.CreateEntry("bomb").Open();
            var block = new byte[1 << 20];
            for (var i = 0; i < 260; i++) bomb.Write(block);
        }
        Assert.True(stream.Length < 2_000_000);
        Assert.Contains("too large", Assert.Throws<AddonException>(() => AddonFiles.Unpack(stream.ToArray(), Path.Combine(_folder, "out"))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Files_that_are_no_addons_are_refused()
    {
        Assert.Throws<AddonException>(() => AddonFiles.Unpack("hello"u8.ToArray(), _folder));
        Assert.Throws<AddonException>(() => AddonFiles.Unpack(Zip(("a.txt", "")), _folder));
    }

    [Theory]
    [InlineData("1.10", "1.9", true)]
    [InlineData("1.0", "1", false)]
    [InlineData("2", "1.9.9.9", true)]
    [InlineData("1.0.0", "1.0", false)]
    public void Versions_are_compared_by_number(string version, string than, bool expected) => Assert.Equal(expected, AddonFiles.IsNewer(version, than));
}

public sealed class AddonServiceTests : DatabaseTest
{
    private const string CatalogAddress = "https://example.com/addons/catalog.json";
    private readonly FakeEngine _engine = new();
    private readonly Files _network = new();
    private SettingsService? _settings;

    private string BuiltIn => Path.Combine(Paths.Root, "built-in");

    private sealed class Files : HttpMessageHandler
    {
        public Dictionary<string, byte[]> Known { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Known.TryGetValue(request.RequestUri!.AbsoluteUri, out var file) ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(file) } : new(HttpStatusCode.NotFound));
    }

    private static string Manifest(string name, string version = "1.0") => $$"""{"manifest_version":3,"name":"{{name}}","version":"{{version}}"}""";

    private string Write(string folder, string name, string version = "1.0")
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "manifest.json"), Manifest(name, version));
        return folder;
    }

    private async Task<AddonService> StartAsync()
    {
        var service = new AddonService(Profile, new BuiltInAddons(BuiltIn), _engine, _settings ??= NewSettings(), new HttpClient(_network), new StartOptions(false), NullLogger<AddonService>.Instance);
        await service.StartAsync();
        await service.RefreshAsync();
        return service;
    }

    private static async Task<InstalledAddon> InstallAsync(AddonService service, CatalogAddon addon)
    {
        using var package = await service.PrepareAsync(addon, CancellationToken.None);
        await service.InstallAsync(package);
        return service.Installed.Single(a => a.CatalogId == addon.Id);
    }

    [Fact]
    public async Task Built_in_addons_are_copied_into_the_profile_and_survive_a_restart()
    {
        Write(Path.Combine(BuiltIn, "dark"), "Dark");
        using (var service = await StartAsync())
        {
            var offer = Assert.Single(service.Catalog);
            Assert.Equal(("dark", "Dark", AddonSource.BuiltIn), (offer.Id, offer.Name, offer.Source));
            var installed = await InstallAsync(service, offer);
            Assert.True(installed.IsEnabled);
            Assert.StartsWith(Profile.Root, installed.Folder, StringComparison.Ordinal);
            await service.SetPinnedAsync(installed, true);
            await service.SetEnabledAsync(installed, false);
        }
        using var next = await StartAsync();
        var kept = Assert.Single(next.Installed);
        Assert.Equal(("Dark", false, true), (kept.Manifest.Name, kept.IsEnabled, kept.IsPinned));
    }

    [Fact]
    public async Task New_versions_of_built_in_addons_replace_the_files_but_keep_the_identity()
    {
        var source = Write(Path.Combine(BuiltIn, "dark"), "Dark");
        File.WriteAllText(Path.Combine(source, "old.js"), "");
        string id;
        using (var service = await StartAsync()) id = (await InstallAsync(service, service.Catalog[0])).EngineId;
        Write(source, "Dark", "1.1");
        File.Delete(Path.Combine(source, "old.js"));
        using var next = await StartAsync();
        var updated = Assert.Single(next.Installed);
        Assert.Equal((id, "1.1"), (updated.EngineId, updated.Manifest.Version));
        Assert.False(File.Exists(Path.Combine(updated.Folder, "old.js")));
    }

    [Fact]
    public async Task Removing_deletes_the_copy_but_never_a_developers_folder()
    {
        var mine = Write(Path.Combine(Paths.Root, "mine"), "Mine");
        Write(Path.Combine(BuiltIn, "dark"), "Dark");
        using var service = await StartAsync();
        var copy = await InstallAsync(service, service.Catalog[0]);
        using (var package = await service.PrepareAsync(mine)) await service.InstallAsync(package);
        Assert.Equal(["Dark", "Mine"], service.Installed.Select(a => a.Manifest.Name));
        foreach (var addon in service.Installed) await service.RemoveAsync(addon);
        Assert.Empty(service.Installed);
        Assert.Empty(_engine.AddonHost.Known);
        Assert.False(Directory.Exists(copy.Folder));
        Assert.True(File.Exists(Path.Combine(mine, "manifest.json")));
    }

    [Fact]
    public async Task Nothing_is_left_behind_when_the_user_or_chromium_refuses()
    {
        var file = Path.Combine(Paths.Root, "a.zip");
        Directory.CreateDirectory(Paths.Root);
        File.WriteAllBytes(file, AddonFilesTests.Zip(("manifest.json", Manifest("Zipped"))));
        using var service = await StartAsync();
        using (var package = await service.PrepareAsync(file)) Assert.True(Directory.Exists(package.Folder));
        var root = Path.Combine(Profile.Root, "Addons");
        Assert.Empty(Directory.EnumerateDirectories(root));

        _engine.AddonHost.Refuses = true;
        using (var package = await service.PrepareAsync(file)) await Assert.ThrowsAsync<AddonException>(() => service.InstallAsync(package));
        Assert.Empty(Directory.EnumerateDirectories(root));
        Assert.Empty(service.Installed);
    }

    [Fact]
    public async Task Chromium_gets_back_what_it_lost()
    {
        Write(Path.Combine(BuiltIn, "dark"), "Dark");
        using var service = await StartAsync();
        await InstallAsync(service, service.Catalog[0]);
        _engine.AddonHost.Known.Clear();
        await service.RefreshAsync();
        Assert.Single(_engine.AddonHost.Known);
        Assert.True(Assert.Single(service.Installed).IsEnabled);
    }

    [Fact]
    public async Task Damaged_addons_stay_listed_so_they_can_be_removed()
    {
        Write(Path.Combine(BuiltIn, "dark"), "Dark");
        using var service = await StartAsync();
        var addon = await InstallAsync(service, service.Catalog[0]);
        File.WriteAllText(Path.Combine(addon.Folder, "manifest.json"), "{");
        await service.RefreshAsync();
        Assert.Contains("damaged", Assert.Single(service.Installed).Manifest.Description, StringComparison.Ordinal);
        await service.RemoveAsync(service.Installed[0]);
        Assert.Empty(service.Installed);
    }

    [Fact]
    public async Task Catalogue_addons_are_only_used_when_their_hash_fits()
    {
        var file = AddonFilesTests.Zip(("manifest.json", Manifest("Remote")));
        _network.Known["https://example.com/addons/remote.zip"] = file;
        void Offer(string hash, string version = "1.0") => _network.Known[CatalogAddress] = JsonSerializer.SerializeToUtf8Bytes(new { addons = new object[]
        {
            new { id = "remote", name = "Remote", version, download = "remote.zip", sha256 = hash, homepage = "javascript:alert(1)" },
            new { id = "insecure", name = "Insecure", version, download = "http://example.com/a.zip", sha256 = hash },
            new { id = "../bad", name = "Bad", version, download = "a.zip", sha256 = hash },
            new { id = "unsigned", name = "No hash", version, download = "a.zip" },
        } });
        Offer(Convert.ToHexString(SHA256.HashData(file)));
        using var service = await StartAsync();
        await service.RefreshCatalogAsync(CancellationToken.None);
        Assert.Empty(service.Catalog);

        _settings!.Set(BrowserSettings.AddonCatalog, CatalogAddress);
        await service.RefreshCatalogAsync(CancellationToken.None);
        var offer = Assert.Single(service.Catalog);
        Assert.Equal(("remote", "https://example.com/addons/remote.zip", ""), (offer.Id, offer.Location, offer.Homepage));
        var first = await InstallAsync(service, offer);

        // An update keeps the folder, because Chromium derives the identity from it.
        var newer = AddonFilesTests.Zip(("manifest.json", Manifest("Remote", "2.0")));
        _network.Known["https://example.com/addons/remote.zip"] = newer;
        await Assert.ThrowsAsync<AddonException>(() => service.PrepareAsync(offer, CancellationToken.None));
        Offer(Convert.ToHexString(SHA256.HashData(newer)), "2.0");
        await service.RefreshCatalogAsync(CancellationToken.None);
        var second = await InstallAsync(service, service.Catalog[0]);
        Assert.Equal((first.Key, first.EngineId, "2.0"), (second.Key, second.EngineId, second.Manifest.Version));
    }

    [Fact]
    public async Task Unreadable_catalogues_are_reported()
    {
        using var service = await StartAsync();
        _settings!.Set(BrowserSettings.AddonCatalog, CatalogAddress);
        await Assert.ThrowsAsync<AddonException>(() => service.RefreshCatalogAsync(CancellationToken.None));
        _network.Known[CatalogAddress] = "<html>"u8.ToArray();
        await Assert.ThrowsAsync<AddonException>(() => service.RefreshCatalogAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Delivered_addons_are_complete()
    {
        // The real ones, as they lie next to the program.
        var folder = Path.Combine(FindRoot(), "addons");
        using var service = new AddonService(Profile, new BuiltInAddons(folder), _engine, NewSettings(), new HttpClient(_network), new StartOptions(false), NullLogger<AddonService>.Instance);
        await service.StartAsync();
        Assert.Equal(["dark-pages", "floating-video", "free-copy", "json-viewer", "video-speed"], service.Catalog.Select(a => a.Id).Order(StringComparer.Ordinal));
        foreach (var addon in service.Catalog)
        {
            var manifest = AddonFiles.ReadManifest(addon.Location);
            Assert.True(File.Exists(Path.Combine(addon.Location, manifest.IconFile)) && manifest.IconFile.Length > 0);
            Assert.True(manifest.PopupPage.Length == 0 || File.Exists(Path.Combine(addon.Location, manifest.PopupPage)));
            Assert.True(addon.Description.Length > 20);
        }
    }

    private static string FindRoot()
    {
        var folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "eWeb.sln"))) folder = Path.GetDirectoryName(folder) ?? throw new InvalidOperationException("The solution was not found.");
        return folder;
    }
}

public sealed class AddonPageTests : ShellTest
{
    private static readonly AddonManifest Manifest = new("Dark", "1.0", "Darkens pages", "eWeb", ["Read and change everything on all websites"], "", "popup.html", "");
    private static readonly CatalogAddon Offer = new("dark", "Dark", "Darkens pages", "eWeb", "1.0", "C:\\dark", "", "", AddonSource.BuiltIn);

    private AddonsViewModel OpenPage()
    {
        Window.OpenInternal("extensions");
        return Assert.IsType<AddonsViewModel>(Window.ActiveTab.Element);
    }

    private void Prepare()
    {
        Addons.Offers.Add(Offer);
        Addons.Package = new AddonPackage("C:\\dark", Manifest, AddonSource.BuiltIn, "dark", isTemporary: false);
    }

    [Fact]
    public async Task Nothing_is_installed_without_a_yes()
    {
        Prepare();
        var page = OpenPage();
        Dialogs.Confirmations.Enqueue(false);
        await page.InstallCommand.ExecuteAsync(page.Catalog[0]);
        Assert.Empty(Addons.Items);
        Dialogs.Confirmations.Enqueue(true);
        await page.InstallCommand.ExecuteAsync(page.Catalog[0]);
        Assert.Equal(["Add Dark?", "Add Dark?"], Dialogs.Asked);
        Assert.Equal("Dark", Assert.Single(page.Installed).Name);
        Assert.True(page.Catalog[0].IsInstalled);
    }

    [Fact]
    public async Task Newer_versions_are_offered_as_updates()
    {
        Prepare();
        Addons.Items.Add(new("k", "abc", "dark", AddonSource.BuiltIn, "C:\\x", Manifest with { Version = "0.9" }, true, false));
        var page = OpenPage();
        Assert.Equal("Update", page.Catalog[0].Action);
        Dialogs.Confirmations.Enqueue(true);
        await page.InstallCommand.ExecuteAsync(page.Catalog[0]);
        Assert.Equal(["Update Dark?"], Dialogs.Asked);
        Assert.Equal("1.0", Assert.Single(Addons.Items).Manifest.Version);
    }

    [Fact]
    public void Switches_pins_and_the_toolbar_follow_each_other()
    {
        Addons.Items.Add(new("k", "abc", "dark", AddonSource.BuiltIn, "C:\\x", Manifest, true, false));
        var page = OpenPage();
        Assert.Empty(Window.Addons.Pinned);
        page.Installed[0].IsPinned = true;
        Assert.Equal("Dark", Assert.Single(Window.Addons.Pinned).Name);
        page.Installed[0].IsEnabled = false;
        Assert.Empty(Window.Addons.Pinned);
        Assert.False(Window.Addons.Items[0].HasPopup);
    }

    [Fact]
    public async Task Problems_are_shown_and_removal_is_confirmed()
    {
        Addons.Items.Add(new("k", "abc", "dark", AddonSource.BuiltIn, "C:\\x", Manifest, true, false));
        var page = OpenPage();
        Dialogs.Confirmations.Enqueue(false);
        await page.RemoveCommand.ExecuteAsync(page.Installed[0]);
        Assert.Single(Addons.Items);
        Addons.Problem = "It is broken.";
        page.Installed[0].IsEnabled = false;
        Assert.Equal("It is broken.", page.Error);
        Assert.True(page.Installed[0].IsEnabled);
    }

    [Fact]
    public void Popups_belong_to_the_addon_and_never_open_in_private_windows()
    {
        Addons.Items.Add(new("k", "abcdefghijklmnop", "dark", AddonSource.BuiltIn, "C:\\x", Manifest, true, true));
        var requests = new List<Uri>();
        Window.AddonPageRequested += (_, request) => requests.Add(request.Address);
        Window.Addons.Open(Window.Addons.Pinned[0]);
        Assert.Equal("chrome-extension://abcdefghijklmnop/popup.html", Assert.Single(requests).AbsoluteUri);
        Assert.Null((Addons.Items[0] with { Manifest = Manifest with { PopupPage = "https://evil.example/" } }).Popup);
        Assert.Null((Addons.Items[0] with { Manifest = Manifest with { PopupPage = "//other/popup.html" } }).Popup);

        var secret = NewWindow(isPrivate: true);
        Assert.Empty(secret.Addons.Pinned);
        Assert.Empty(secret.Addons.Items);
    }
}

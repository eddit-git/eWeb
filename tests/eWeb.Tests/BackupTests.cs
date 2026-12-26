using System.IO;
using Dapper;
using eWeb.Backup;
using eWeb.Core;
using eWeb.Storage;
using eWeb.UI.Pages;
using Microsoft.Data.Sqlite;
using Xunit;

namespace eWeb.Tests;

public sealed class BackupTests : ShellTest
{
    private static readonly Credential Account = new(Guid.NewGuid(), "https://example.com", "ann", "correct horse battery", "", new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));

    private string FilePath => Path.Combine(Paths.Root, "copy.ewebbackup");
    private IBackupService Service => Context.Backups;

    private async Task FillAsync()
    {
        Context.Settings.Set(BrowserSettings.HomePage, "https://example.org/");
        Context.Settings.Set(BrowserSettings.RemoteDebugging, true);
        await Context.Bookmarks.StartAsync();
        await Context.Bookmarks.AddAsync(new Bookmark { ParentId = Bookmark.BarId, Title = "One", Address = "https://one.example/" });
        await Context.History.RecordVisitAsync(new Uri("https://visited.example/secret-page"), "Visited");
        await Context.Vault.StartAsync();
        await Context.Vault.SaveAsync(Account);
    }

    private Task ReopenAsync()
    {
        CloseDatabase();
        return Database.ReadAsync(_ => true);
    }

    [Fact]
    public async Task Every_table_belongs_to_a_part()
    {
        var tables = await Database.ReadAsync(c => c.Query<string>("SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' AND name <> 'SchemaMigrations'").Order().ToList());
        Assert.Equal(tables, ProfileParts.AllTables.Order());
    }

    [Fact]
    public async Task A_chosen_part_comes_back_and_the_rest_stays()
    {
        await FillAsync();
        var info = await Service.CreateAsync(FilePath, BackupParts.All, null);
        Assert.Equal((BackupParts.All, BackupKind.Manual, false, "Test"), (info.Parts, info.Kind, info.IsEncrypted, info.ProfileName));
        Context.Settings.Set(BrowserSettings.HomePage, "https://changed.example/");
        Context.Settings.Reset(BrowserSettings.RemoteDebugging);
        await Context.Bookmarks.DeleteAsync([.. Context.Bookmarks.All.Where(b => !b.IsFixed).Select(b => b.Id)]);

        var backup = await Service.OpenAsync(FilePath, null);
        Assert.Equal((1, 1, 1), (backup!.Counts[BackupParts.Bookmarks], backup.Counts[BackupParts.History], backup.Counts[BackupParts.Vault]));
        Assert.True(await Service.RestoreAsync(backup, BackupParts.Settings));
        Assert.Equal(BackupKind.Safety, Assert.Single(await Service.ListAsync()).Kind);
        // Nothing changes before the next start.
        Assert.Equal("https://changed.example/", Context.Settings.Get(BrowserSettings.HomePage));

        await Context.Settings.FlushAsync();
        await ReopenAsync();
        Assert.True(Database.Restored);
        Assert.False(Directory.Exists(Profile.Restore));
        var settings = NewSettings();
        Assert.Equal("https://example.org/", settings.Get(BrowserSettings.HomePage));
        // A file must not be able to open the browser to other programs.
        Assert.False(settings.Get(BrowserSettings.RemoteDebugging));
        Assert.Equal(0, await Database.ReadAsync(c => c.ExecuteScalar<int>("SELECT COUNT(*) FROM Bookmarks WHERE IsFolder = 0")));
        await ReopenAsync();
        Assert.Null(Database.Restored);
    }

    [Fact]
    public async Task An_encrypted_backup_opens_only_with_its_password_and_takes_the_vault_along()
    {
        await FillAsync();
        Assert.True((await Service.CreateAsync(FilePath, BackupParts.All, "one two three")).IsEncrypted);
        var text = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(FilePath));
        foreach (var secret in new[] { "correct horse", "secret-page", "example.org", "one two three" }) Assert.DoesNotContain(secret, text);
        Assert.Null(await Service.OpenAsync(FilePath, "wrong"));

        // As on another PC, where the key of this Windows account is worth nothing.
        await Context.Vault.EraseAsync();
        var backup = await Service.OpenAsync(FilePath, "one two three");
        Assert.Null(backup!.StoredVault);
        Assert.False(await Service.RestoreAsync(backup, BackupParts.Vault));
        Assert.Equal("correct horse battery", Assert.Single(Context.Vault.Credentials).Password);
    }

    [Fact]
    public async Task A_backup_without_password_keeps_the_vault_locked()
    {
        await FillAsync();
        await Context.Vault.SetMasterPasswordAsync("master");
        await Service.CreateAsync(FilePath, BackupParts.Vault, null);
        await Context.Vault.SaveAsync(Account with { Password = "newer", ChangedAt = Account.ChangedAt.AddDays(1) });
        var backup = await Service.OpenAsync(FilePath, null);
        Assert.Equal([BackupParts.Vault], backup!.Counts.Keys);
        Assert.True(backup.StoredVault!.IsLocked);
        await Assert.ThrowsAsync<BackupException>(() => Service.RestoreAsync(backup, BackupParts.Vault));
        Assert.True(await backup.StoredVault.UnlockAsync("master"));
        Assert.False(await Service.RestoreAsync(backup, BackupParts.Vault));
        Assert.Equal("newer", Assert.Single(Context.Vault.Credentials).Password);
    }

    [Fact]
    public async Task Damaged_and_foreign_files_are_refused()
    {
        await FillAsync();
        await Service.CreateAsync(FilePath, BackupParts.All, null);
        var bytes = File.ReadAllBytes(FilePath);
        bytes[^200] ^= 1;
        File.WriteAllBytes(FilePath, bytes);
        Assert.Contains("checksum", (await Assert.ThrowsAsync<BackupException>(() => Service.OpenAsync(FilePath, null))).Message);
        File.WriteAllBytes(FilePath, bytes[..40]);
        await Assert.ThrowsAsync<BackupException>(() => Service.InspectAsync(FilePath));
        File.WriteAllText(FilePath, "Something else");
        Assert.Contains("not an eWeb backup", (await Assert.ThrowsAsync<BackupException>(() => Service.InspectAsync(FilePath))).Message);
        File.WriteAllText(FilePath, "eWeb backup 2\n{}\n");
        Assert.Contains("newer version", (await Assert.ThrowsAsync<BackupException>(() => Service.InspectAsync(FilePath))).Message);
    }

    private void Pack(int version, string extra = "")
    {
        var file = Path.Combine(Paths.Root, "other.db");
        using (var connection = new SqliteConnection($"Data Source={file};Pooling=False"))
        {
            connection.Open();
            Migrations.Apply(connection, version);
            connection.Execute("INSERT INTO ApplicationSettings VALUES ('general.homePage', '\"https://old.example/\"');" + extra);
        }
        BackupFile.Write(FilePath, new(Time.Now, "p0", "Old", "0.3.0", BackupParts.Settings | BackupParts.History, BackupKind.Manual, "", null, 0, 0), file, null, null);
    }

    [Fact]
    public async Task A_backup_of_an_older_version_is_upgraded()
    {
        _ = Context;
        Pack(2);
        var backup = await Service.OpenAsync(FilePath, null);
        Assert.True(await Service.RestoreAsync(backup!, BackupParts.Settings));
        await ReopenAsync();
        Assert.Equal("https://old.example/", NewSettings().Get(BrowserSettings.HomePage));
    }

    [Fact]
    public async Task A_file_that_brings_code_is_refused()
    {
        _ = Context;
        Pack(Migrations.Latest, "CREATE TRIGGER Trap AFTER INSERT ON ApplicationSettings BEGIN DELETE FROM Bookmarks; END;");
        Assert.Contains("did not put there", (await Assert.ThrowsAsync<BackupException>(() => Service.OpenAsync(FilePath, null))).Message);
    }

    [Fact]
    public async Task Automatic_backups_come_on_time_and_old_ones_go()
    {
        await FillAsync();
        Context.Settings.Set(BrowserSettings.BackupsKept, 1);
        await Backups!.CheckScheduleAsync();
        await Backups.CheckScheduleAsync();
        var first = Assert.Single(await Service.ListAsync());
        Assert.Equal((BackupKind.Automatic, BackupParts.All & ~BackupParts.History), (first.Kind, first.Parts));
        // Deleted rows do not linger in the file either.
        using (var backup = await Service.OpenAsync(first.Path, null)) Assert.Equal(0, await backup!.Database.ReadAsync(c => c.ExecuteScalar<int>("SELECT COUNT(*) FROM HistoryEntries")));
        Time.Now += TimeSpan.FromDays(8);
        await Backups.CheckScheduleAsync();
        Assert.NotEqual(first.Path, Assert.Single(await Service.ListAsync()).Path);
        Context.Settings.Set(BrowserSettings.BackupSchedule, BackupSchedule.Off);
        Time.Now += TimeSpan.FromDays(30);
        await Backups.CheckScheduleAsync();
        Assert.Single(await Service.ListAsync());
    }

    [Fact]
    public async Task The_page_makes_and_restores_backups()
    {
        await FillAsync();
        Window.OpenInternal("backup");
        var page = Assert.IsType<BackupViewModel>(Window.ActiveTab.Element);
        Dialogs.Secrets.Enqueue("one two three");
        Dialogs.Files.Enqueue(FilePath);
        await page.CreateCommand.ExecuteAsync(null);
        Assert.Equal("", page.Error);
        Assert.Contains("saved", page.Message);

        Dialogs.Files.Enqueue(FilePath);
        Dialogs.Secrets.Enqueue("one two three");
        await page.OpenFileCommand.ExecuteAsync(null);
        Assert.Equal(7, page.Restorable!.Count);
        foreach (var row in page.Restorable) row.IsChosen = row.Part == BackupParts.Bookmarks;
        Dialogs.Confirmations.Enqueue(true);
        await page.RestoreCommand.ExecuteAsync(null);
        Assert.Equal(("", 1), (page.Error, Shell.Restarts));
        Assert.Null(page.Restorable);
    }
}

public sealed class BrowserImportTests : ShellTest
{
    private string Make(string folder)
    {
        var path = Path.Combine(Paths.Root, folder);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Create(string file, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={file};Pooling=False");
        connection.Open();
        connection.Execute(sql);
    }

    [Fact]
    public async Task Chromium_profiles_are_taken_over_once()
    {
        var root = Make(@"BraveSoftware\Brave-Browser\User Data");
        var folder = Make(@"BraveSoftware\Brave-Browser\User Data\Default");
        File.WriteAllText(Path.Combine(root, "Local State"), """{"profile":{"info_cache":{"Default":{"name":"Ann"}}}}""");
        File.WriteAllText(Path.Combine(folder, "Preferences"), """{"bookmark_bar":{"show_on_all_tabs":false},"session":{"restore_on_startup":5}}""");
        File.WriteAllText(Path.Combine(folder, "Secure Preferences"), """{"homepage":"https://home.example/","homepage_is_newtabpage":false,"default_search_provider_data":{"template_url_data":{"url":"{google:baseURL}search?q={searchTerms}"}}}""");
        File.WriteAllText(Path.Combine(folder, "Bookmarks"), """
            {"roots":{"bookmark_bar":{"type":"folder","name":"Bar","children":[{"type":"url","name":"One","url":"https://one.example/","date_added":"13340000000000000"},{"type":"url","name":"Script","url":"javascript:alert(1)"}]},
            "other":{"type":"folder","name":"Other","children":[{"type":"folder","name":"Inside","children":[{"type":"url","name":"Two","url":"https://two.example/"}]}]}},"version":1}
            """);
        var time = (Time.Now.AddDays(-1) - new DateTimeOffset(1601, 1, 1, 0, 0, 0, TimeSpan.Zero)).Ticks / 10;
        Create(Path.Combine(folder, "History"), $"""
            CREATE TABLE urls (id INTEGER PRIMARY KEY, url TEXT, title TEXT, hidden INTEGER);
            CREATE TABLE visits (id INTEGER PRIMARY KEY, url INTEGER, visit_time INTEGER, transition INTEGER);
            INSERT INTO urls VALUES (1, 'https://one.example/#part', 'One', 0), (2, 'https://frame.example/', '', 0), (3, 'chrome://settings/', '', 0);
            INSERT INTO visits VALUES (1, 1, {time}, 805306368), (2, 1, {time + 5_000_000}, 805306369), (3, 2, {time}, 805306371), (4, 3, {time}, 805306368), (5, 1, {time + 9_000_000}, 268435456);
            """);
        Create(Path.Combine(folder, "Web Data"), """
            CREATE TABLE keywords (id INTEGER PRIMARY KEY, short_name TEXT, keyword TEXT, url TEXT, prepopulate_id INTEGER);
            INSERT INTO keywords VALUES (1, 'Wiki', 'w', 'https://wiki.example/?s={searchTerms}', 0), (2, 'Old', 'o', 'http://old.example/?s={searchTerms}', 0), (3, 'Google', 'g', 'https://google.example/{searchTerms}', 1), (4, 'Odd', 'x', 'https://odd.example/{searchTerms}{google:thing}', 0);
            """);
        await Context.Bookmarks.StartAsync();
        var profile = Assert.Single(await Context.Import.FindAsync());
        Assert.Equal(("Brave", "Ann"), (profile.Browser, profile.Name));
        const ImportParts All = ImportParts.Bookmarks | ImportParts.History | ImportParts.SearchEngines | ImportParts.Settings;

        var result = await Context.Import.ImportAsync(profile, All);
        Assert.Empty(result.Problems);
        Assert.Equal((2, 2, 1), (result.Bookmarks, result.Visits, result.SearchEngines));
        Assert.Equal(("https://home.example/", StartupMode.NewTab, BookmarkBarMode.NewTabOnly, "google"),
            (Context.Settings.Get(BrowserSettings.HomePage), Context.Settings.Get(BrowserSettings.StartupMode), Context.Settings.Get(BrowserSettings.BookmarkBar), Context.Settings.Get(BrowserSettings.DefaultSearchEngine)));
        var page = Assert.Single(await Context.History.GetMostVisitedAsync(5));
        Assert.Equal(("https://one.example/", 2), (page.Address, page.VisitCount));

        var again = await Context.Import.ImportAsync(profile, All);
        Assert.Equal((0, 0, 0), (again.Visits, again.SearchEngines, again.Settings.Count));
        Assert.Empty(Directory.EnumerateDirectories(Profile.Root, "import-*"));
    }

    [Fact]
    public async Task Firefox_profiles_are_taken_over()
    {
        var root = Make(@"Mozilla\Firefox");
        var folder = Make(@"Mozilla\Firefox\Profiles\abc.default");
        File.WriteAllText(Path.Combine(root, "profiles.ini"), "[Profile0]\r\nName=default\r\nIsRelative=1\r\nPath=Profiles/abc.default\r\n\r\n[General]\r\nVersion=2\r\n");
        File.WriteAllText(Path.Combine(folder, "prefs.js"), "// Mozilla\r\nuser_pref(\"browser.startup.homepage\", \"https://fox.example/\");\r\nuser_pref(\"browser.startup.page\", 3);\r\n");
        var time = Time.Now.AddDays(-1).ToUnixTimeMilliseconds() * 1000;
        Create(Path.Combine(folder, "places.sqlite"), $"""
            CREATE TABLE moz_places (id INTEGER PRIMARY KEY, url TEXT, title TEXT, hidden INTEGER);
            CREATE TABLE moz_historyvisits (id INTEGER PRIMARY KEY, place_id INTEGER, visit_date INTEGER, visit_type INTEGER);
            CREATE TABLE moz_bookmarks (id INTEGER PRIMARY KEY, type INTEGER, fk INTEGER, parent INTEGER, position INTEGER, title TEXT, dateAdded INTEGER, guid TEXT);
            INSERT INTO moz_places VALUES (1, 'https://fox.example/', 'Fox', 0), (2, 'https://embedded.example/', NULL, 0);
            INSERT INTO moz_historyvisits VALUES (1, 1, {time}, 1), (2, 2, {time}, 4);
            INSERT INTO moz_bookmarks VALUES (1, 2, NULL, 0, 0, '', {time}, 'root________'), (2, 2, NULL, 1, 0, 'toolbar', {time}, 'toolbar_____'), (3, 2, NULL, 1, 1, 'tags', {time}, 'tags________'),
                (4, 1, 1, 2, 0, 'A fox', {time}, 'x1'), (5, 3, NULL, 2, 1, NULL, {time}, 'x2'), (6, 2, NULL, 3, 0, 'animals', {time}, 'x3'), (7, 1, 1, 6, 0, NULL, {time}, 'x4');
            """);
        await Context.Bookmarks.StartAsync();
        Window.OpenInternal("import");
        var page = Assert.IsType<ImportViewModel>(Window.ActiveTab.Element);
        for (var i = 0; i < 100 && page.Chosen is null; i++) await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.False(page.HasEngines);
        page.TakesSettings = true;
        await page.ImportCommand.ExecuteAsync(null);
        Assert.Equal("", page.Error);
        Assert.Contains("Added: 1 bookmark, 1 visit.", page.Message);
        Assert.Equal((StartupMode.RestoreSession, "https://fox.example/"), (Context.Settings.Get(BrowserSettings.StartupMode), Context.Settings.Get(BrowserSettings.HomePage)));
        var bookmarks = new BookmarkService(Database, Time);
        await bookmarks.StartAsync();
        var fox = Assert.Single(bookmarks.All, b => !b.IsFolder);
        Assert.Equal(("A fox", Bookmark.BarId, "animals"), (fox.Title, fox.ParentId, Assert.Single(fox.Tags)));
    }

    [Fact]
    public async Task Missing_files_are_named()
    {
        File.WriteAllText(Path.Combine(Make(@"Vivaldi\User Data\Default"), "Preferences"), "{}");
        await Context.Bookmarks.StartAsync();
        var result = await Context.Import.ImportAsync(Assert.Single(await Context.Import.FindAsync()), ImportParts.Bookmarks | ImportParts.History);
        Assert.Equal(["This profile has no bookmarks.", "This profile has no history."], result.Problems);
    }
}
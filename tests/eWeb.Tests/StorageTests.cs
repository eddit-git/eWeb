using System.IO;
using Dapper;
using eWeb.Core;
using eWeb.Profiles;
using eWeb.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace eWeb.Tests;

/// <summary>A real profile database in a temporary folder.</summary>
public abstract class DatabaseTest : IDisposable
{
    protected readonly AppPaths Paths = new(Path.Combine(Path.GetTempPath(), "eweb-unit-" + Guid.NewGuid().ToString("N")));
    protected readonly FakeTime Time = new();
    private ProfileDatabase? _database;

    protected ProfilePaths Profile => Paths.ForProfile("p1");
    protected ProfileDatabase Database => _database ??= new(Profile, NullLogger<ProfileDatabase>.Instance);

    protected SettingsService NewSettings() => new(Database, NullLogger<SettingsService>.Instance);

    protected void CloseDatabase()
    {
        _database?.Dispose();
        _database = null;
    }

    public void Dispose()
    {
        CloseDatabase();
        if (Directory.Exists(Paths.Root)) Directory.Delete(Paths.Root, recursive: true);
        GC.SuppressFinalize(this);
    }

    protected sealed class FakeTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}

public class ProfileDatabaseTests : DatabaseTest
{
    [Fact]
    public async Task Migrations_run_once_and_data_survives_reopening()
    {
        await Database.WriteAsync(c => { c.Execute("INSERT INTO ApplicationSettings VALUES ('a', '1')"); });
        CloseDatabase();
        Assert.Equal("1", await Database.ReadAsync(c => c.ExecuteScalar<string>("SELECT Value FROM ApplicationSettings WHERE Key = 'a'")));
        Assert.Equal("wal", await Database.ReadAsync(c => c.ExecuteScalar<string>("PRAGMA journal_mode")));
        Assert.Null(Database.DamagedCopy);
    }

    [Fact]
    public async Task Closing_waits_for_running_work_and_refuses_new_work()
    {
        var database = Database;
        var running = database.ReadAsync(_ => { Thread.Sleep(200); return 1; });
        await Task.Delay(50, TestContext.Current.CancellationToken);
        CloseDatabase();
        Assert.True(running.IsCompleted);
        File.Delete(Profile.Database);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => database.ReadAsync(_ => 1));
    }

    [Fact]
    public async Task A_failed_write_changes_nothing()
    {
        await Assert.ThrowsAnyAsync<Exception>(() => Database.WriteAsync(c =>
        {
            c.Execute("INSERT INTO ApplicationSettings VALUES ('a', '1')");
            c.Execute("INSERT INTO ApplicationSettings VALUES ('a', '2')");
        }));
        Assert.Equal(0, await Database.ReadAsync(c => c.ExecuteScalar<int>("SELECT COUNT(*) FROM ApplicationSettings")));
    }

    [Fact]
    public async Task A_damaged_database_is_set_aside_and_replaced()
    {
        Directory.CreateDirectory(Profile.Root);
        await File.WriteAllTextAsync(Profile.Database, new string('x', 5000), TestContext.Current.CancellationToken);
        Assert.NotNull(Database.DamagedCopy);
        Assert.True(File.Exists(Database.DamagedCopy));
        Assert.Equal(0, await Database.ReadAsync(c => c.ExecuteScalar<int>("SELECT COUNT(*) FROM HistoryEntries")));
    }

    [Fact]
    public async Task A_database_from_a_newer_version_is_refused_untouched()
    {
        await Database.WriteAsync(c => { c.Execute("INSERT INTO SchemaMigrations VALUES (9999, 0)"); });
        CloseDatabase();
        Assert.Throws<InvalidOperationException>(() => Database);
        Assert.True(File.Exists(Profile.Database));
    }
}

public class SettingsServiceTests : DatabaseTest
{
    [Fact]
    public async Task Values_persist_and_reset_returns_to_the_default()
    {
        var settings = NewSettings();
        settings.Set(BrowserSettings.HomePage, "https://example.com");
        settings.Set(BrowserSettings.StartupMode, StartupMode.HomePage);
        await settings.FlushAsync();

        var reloaded = NewSettings();
        Assert.Equal("https://example.com", reloaded.Get(BrowserSettings.HomePage));
        Assert.Equal(StartupMode.HomePage, reloaded.Get(BrowserSettings.StartupMode));
        Assert.True(reloaded.IsModified(BrowserSettings.HomePage));

        reloaded.Reset(BrowserSettings.HomePage);
        await reloaded.FlushAsync();
        Assert.Equal("", NewSettings().Get(BrowserSettings.HomePage));
    }

    [Fact]
    public void Invalid_values_are_rejected()
    {
        var settings = NewSettings();
        Assert.Throws<ArgumentException>(() => settings.Set(BrowserSettings.HomePage, "javascript:alert(1)"));
        Assert.Throws<ArgumentException>(() => settings.Set(BrowserSettings.HistoryDays, 12));
        Assert.Throws<ArgumentException>(() => settings.Set(BrowserSettings.StartupMode, (StartupMode)99));
    }

    [Fact]
    public async Task Unreadable_stored_values_fall_back_to_the_default()
    {
        await Database.WriteAsync(c => { c.Execute("INSERT INTO ApplicationSettings VALUES ('history.days', '\"soon\"'), ('startup.mode', '\"Nonsense\"'), ('gone.setting', '1')"); });
        var settings = NewSettings();
        Assert.Equal(90, settings.Get(BrowserSettings.HistoryDays));
        Assert.Equal(StartupMode.RestoreSession, settings.Get(BrowserSettings.StartupMode));
    }

    [Fact]
    public void Every_setting_is_complete()
    {
        Assert.Equal(BrowserSettings.All.Count, BrowserSettings.All.Select(s => s.Key).Distinct().Count());
        Assert.All(BrowserSettings.All, s =>
        {
            Assert.False(string.IsNullOrWhiteSpace(s.Title));
            Assert.False(string.IsNullOrWhiteSpace(s.Description));
            Assert.Equal(s.DefaultValue, s.Normalize(s.DefaultValue));
        });
    }
}

public class HistoryServiceTests : DatabaseTest
{
    private HistoryService History => field ??= new(Database, NewSettings(), Time);

    [Fact]
    public async Task Visits_are_counted_without_credentials_or_fragments()
    {
        await History.RecordVisitAsync(new Uri("https://user:secret@example.com/a?b=1#one"), "A");
        await History.RecordVisitAsync(new Uri("https://example.com/a?b=1#two"), "");
        await History.RecordVisitAsync(new Uri("about:blank"), "");
        var visits = await History.GetVisitsAsync(new());
        Assert.Equal(2, visits.Count);
        var entry = visits[0];
        Assert.Equal("https://example.com/a?b=1", entry.Address);
        Assert.Equal("A", entry.Title);
        Assert.Equal(2, entry.VisitCount);
        Assert.Equal(Time.Now, entry.Time);
    }

    [Fact]
    public async Task Search_treats_wildcards_as_text()
    {
        await History.RecordVisitAsync(new Uri("https://one.example/"), "100% sure");
        await History.RecordVisitAsync(new Uri("https://two.example/"), "100 things");
        Assert.Equal("https://one.example/", Assert.Single(await History.GetVisitsAsync(new("100%"))).Address);
    }

    [Fact]
    public async Task Suggestions_prefer_the_typed_host_then_frequent_pages()
    {
        for (var i = 0; i < 5; i++) await History.RecordVisitAsync(new Uri("https://blog.example/news"), "All the news");
        await History.RecordVisitAsync(new Uri("https://news.example/"), "Front page");
        var suggestions = await History.SuggestAsync("news", 5);
        Assert.Equal(["https://news.example/", "https://blog.example/news"], suggestions.Select(s => s.Address));
    }

    [Fact]
    public async Task Deletion_and_expiry_remove_only_what_they_should()
    {
        await History.RecordVisitAsync(new Uri("https://old.example/"), "");
        Time.Now = Time.Now.AddDays(91);
        await History.RecordVisitAsync(new Uri("https://new.example/"), "");
        await History.RecordVisitAsync(new Uri("https://new.example/b"), "");
        await History.ExpireAsync();
        Assert.Equal(2, (await History.GetVisitsAsync(new())).Count);
        await History.DeleteHostAsync("new.example");
        Assert.Empty(await History.GetVisitsAsync(new()));
    }

    [Fact]
    public async Task Nothing_is_recorded_when_history_is_off()
    {
        var settings = NewSettings();
        settings.Set(BrowserSettings.RecordHistory, false);
        var history = new HistoryService(Database, settings, Time);
        await history.RecordVisitAsync(new Uri("https://example.com/"), "");
        Assert.Empty(await history.GetVisitsAsync(new()));
    }
}

public class SessionManagerTests : DatabaseTest
{
    private static SessionState State(string address) => new([new SavedWindow([new TabState(address, "T") { IsPinned = true }], 0) { Width = 800 }]);

    private SessionManager NewManager() => new(Database, Time, NullLogger<SessionManager>.Instance);

    [Fact]
    public async Task The_next_run_gets_the_last_session_and_knows_whether_it_crashed()
    {
        var first = NewManager();
        await first.BeginAsync();
        Assert.Null(first.Previous);
        Assert.False(first.PreviousRunCrashed);
        await first.SaveCurrentAsync(State("https://one.example/"));
        await first.SaveCurrentAsync(State("https://two.example/"));

        var afterCrash = NewManager();
        await afterCrash.BeginAsync();
        Assert.True(afterCrash.PreviousRunCrashed);
        var tab = Assert.Single(Assert.Single(afterCrash.Previous!.Windows).Tabs);
        Assert.Equal("https://two.example/", tab.Address);
        Assert.True(tab.IsPinned);
        await afterCrash.EndAsync();

        var afterExit = NewManager();
        await afterExit.BeginAsync();
        Assert.False(afterExit.PreviousRunCrashed);
    }

    [Fact]
    public async Task Named_sessions_are_kept_while_old_snapshots_are_trimmed()
    {
        await NewManager().SaveNamedAsync("Work", State("https://work.example/"));
        for (var i = 0; i < 25; i++)
        {
            Time.Now = Time.Now.AddMinutes(1);
            var run = NewManager();
            await run.BeginAsync();
            await run.SaveCurrentAsync(State($"https://{i}.example/"));
        }
        var saved = await NewManager().GetSavedAsync();
        Assert.Equal(20, saved.Count(s => s.Kind == SessionKind.Snapshot));
        Assert.Equal("Work", Assert.Single(saved, s => s.Kind == SessionKind.Named).Name);
    }
}

public class SearchEngineStoreTests : DatabaseTest
{
    [Fact]
    public async Task Custom_engines_are_validated_saved_and_removable()
    {
        var settings = NewSettings();
        var store = new SearchEngineStore(Database, settings);
        Assert.NotNull(await store.AddAsync("Bad", "x", "https://example.com/"));
        Assert.NotNull(await store.AddAsync("Insecure", "x", "http://example.com/?q={query}"));
        Assert.NotNull(await store.AddAsync("Clash", "G", "https://example.com/?q={query}"));
        Assert.Null(await store.AddAsync("Mine", "m", "https://example.com/?q={query}"));

        var mine = new SearchEngineStore(Database, settings).All.Single(e => e.Name == "Mine");
        Assert.Equal("https://example.com/?q=a%20b", mine.Search("a b").AbsoluteUri);
        settings.Set(BrowserSettings.DefaultSearchEngine, mine.Id);
        Assert.Equal("Mine", store.Default.Name);
        await store.RemoveAsync(mine);
        Assert.Equal("DuckDuckGo", store.Default.Name);
    }
}

public class ProfileManagerTests : DatabaseTest
{
    [Fact]
    public void Profiles_persist_and_have_separate_folders()
    {
        var manager = new ProfileManager(Paths);
        var work = manager.Create("Work", "#34D399");
        manager.SetCurrent(work);

        var reloaded = new ProfileManager(Paths);
        Assert.Equal(["Personal", "Work"], reloaded.Profiles.Select(p => p.Name));
        Assert.Equal(work, reloaded.Current);
        Assert.NotEqual(Paths.ForProfile(reloaded.Profiles[0].Id).Root, Paths.ForProfile(work.Id).Root);
    }

    [Fact]
    public void Deleting_removes_the_data_but_never_the_last_profile()
    {
        var manager = new ProfileManager(Paths);
        var work = manager.Create("Work", "#34D399");
        Directory.CreateDirectory(Paths.ForProfile(work.Id).Engine);
        manager.Delete(work);
        Assert.False(Directory.Exists(Paths.ForProfile(work.Id).Root));
        Assert.Throws<InvalidOperationException>(() => manager.Delete(manager.Profiles[0]));
    }

    [Fact]
    public void Guest_profiles_are_not_saved_and_leftovers_are_removed_at_startup()
    {
        var manager = new ProfileManager(Paths);
        var guest = manager.CreateTemporary("Guest");
        Directory.CreateDirectory(Paths.ForProfile(guest.Id).Engine);
        Assert.DoesNotContain(guest, manager.Profiles);
        _ = new ProfileManager(Paths);
        Assert.False(Directory.Exists(Paths.ForProfile(guest.Id).Root));
    }

    [Fact]
    public void A_damaged_profile_list_is_kept_for_recovery()
    {
        Directory.CreateDirectory(Paths.Root);
        File.WriteAllText(Paths.ProfileList, "{ not json");
        Assert.Single(new ProfileManager(Paths).Profiles);
        Assert.True(File.Exists(Paths.ProfileList + ".damaged"));
    }
}

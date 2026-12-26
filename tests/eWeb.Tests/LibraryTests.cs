using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using Dapper;
using eWeb.Chromium;
using eWeb.Core;
using eWeb.Network;
using eWeb.Security;
using eWeb.Storage;
using eWeb.UI.Pages;
using eWeb.UI.Shell;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace eWeb.Tests;

public class LibraryStorageTests : DatabaseTest
{
    private static readonly byte[] Icon = [1, 2, 3];
    private HistoryService History => field ??= new(Database, NewSettings(), Time);
    private BookmarkService Bookmarks => field ??= new(Database, Time);
    private ReadingList Reading => field ??= new(Database, Time);
    private IconStore Icons => field ??= new(Database, Time);

    private static Bookmark Page(string title, long parent = Bookmark.BarId) => new() { ParentId = parent, Title = title, Address = $"https://{title.ToLowerInvariant()}.example/" };
    private string[] TitlesIn(long folder) => [.. Bookmarks.GetChildren(folder).Select(b => b.Title)];

    [Fact]
    public void An_older_profile_keeps_its_history_when_it_is_upgraded()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        Migrations.Apply(connection, 3);
        connection.Execute("INSERT INTO HistoryEntries (Address, Title, Host, VisitCount, LastVisit) VALUES ('https://a.example/', 'A', 'a.example', 7, 1000)");
        Migrations.Apply(connection);
        Assert.Equal((7, 1000), connection.QuerySingle<(int, long)>("SELECT e.VisitCount, v.Time FROM HistoryVisits v JOIN HistoryEntries e ON e.Id = v.EntryId"));
        Assert.Equal(2, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM Bookmarks"));
    }

    [Fact]
    public async Task Single_visits_can_be_forgotten_and_the_page_goes_with_the_last_one()
    {
        await History.RecordVisitAsync(new Uri("https://a.example/"), "A");
        var first = Time.Now;
        Time.Now = Time.Now.AddHours(1);
        await History.RecordVisitAsync(new Uri("https://a.example/"), "A");
        var visits = await History.GetVisitsAsync(new());
        await History.DeleteVisitsAsync([visits[0].Id]);
        var left = Assert.Single(await History.GetVisitsAsync(new()));
        Assert.Equal((1, first), (left.VisitCount, left.Time));
        Assert.Equal(first, Assert.Single(await History.SuggestAsync("a.ex", 5)).LastVisit);
        await History.DeleteVisitsAsync([left.Id]);
        Assert.Empty(await History.SuggestAsync("a.ex", 5));
    }

    [Fact]
    public async Task Deleting_what_matches_ignores_the_limit_and_leaves_the_rest()
    {
        for (var i = 0; i < 5; i++) await History.RecordVisitAsync(new Uri($"https://a.example/{i}"), "match");
        await History.RecordVisitAsync(new Uri("https://b.example/"), "other");
        await History.DeleteMatchingAsync(new("match", Limit: 1));
        Assert.Equal("b.example", Assert.Single(await History.GetVisitsAsync(new())).Host);
    }

    [Fact]
    public async Task Visits_are_found_by_host_and_day()
    {
        await History.RecordVisitAsync(new Uri("https://a.example/"), "");
        var start = Time.Now;
        Time.Now = Time.Now.AddDays(2);
        await History.RecordVisitAsync(new Uri("https://a.example/"), "");
        await History.RecordVisitAsync(new Uri("https://b.example/"), "");
        Assert.Equal(2, (await History.GetVisitsAsync(new(Host: "a.example"))).Count);
        Assert.Single(await History.GetVisitsAsync(new(From: start, To: start.AddDays(1))));
        var site = (await History.GetSitesAsync("", byVisits: true, 10))[0];
        Assert.Equal(("a.example", 2, 1), (site.Host, site.VisitCount, site.PageCount));
    }

    [Fact]
    public async Task Icons_are_kept_only_for_known_sites_and_leave_with_the_history()
    {
        await Icons.SaveAsync("a.example", Icon);
        Assert.Null(Icons.Find("a.example"));
        await History.RecordVisitAsync(new Uri("https://a.example/"), "");
        await Icons.SaveAsync("a.example", Icon);
        Assert.Equal(Icon, Icons.Find("a.example"));
        await History.DeleteHostAsync("a.example");
        Assert.Equal(0, await Database.ReadAsync(c => c.ExecuteScalar<int>("SELECT COUNT(*) FROM SiteIcons")));
    }

    [Fact]
    public async Task Bookmarks_keep_their_order_through_adding_moving_and_restarting()
    {
        await Bookmarks.StartAsync();
        var a = await Bookmarks.AddAsync(Page("A"));
        await Bookmarks.AddAsync(Page("B"));
        var c = await Bookmarks.AddAsync(Page("C"));
        await Bookmarks.AddAsync(Page("First"), 0);
        Assert.Equal(["First", "A", "B", "C"], TitlesIn(Bookmark.BarId));
        await Bookmarks.MoveAsync([c.Id, a.Id], Bookmark.BarId, 0);
        Assert.Equal(["C", "A", "First", "B"], TitlesIn(Bookmark.BarId));
        await Bookmarks.MoveAsync([c.Id], Bookmark.BarId, 3);
        Assert.Equal(["A", "First", "C", "B"], TitlesIn(Bookmark.BarId));
        var again = new BookmarkService(Database, Time);
        await again.StartAsync();
        Assert.Equal(TitlesIn(Bookmark.BarId), again.GetChildren(Bookmark.BarId).Select(b => b.Title));
    }

    [Fact]
    public async Task Folders_cannot_go_into_themselves_and_take_their_content_along()
    {
        await Bookmarks.StartAsync();
        var outer = await Bookmarks.AddAsync(new Bookmark { ParentId = Bookmark.BarId, IsFolder = true, Title = "Outer" });
        var inner = await Bookmarks.AddAsync(new Bookmark { ParentId = outer.Id, IsFolder = true, Title = "Inner" });
        var page = await Bookmarks.AddAsync(Page("P", inner.Id) with { Tags = ["x"] });
        await Assert.ThrowsAsync<ArgumentException>(() => Bookmarks.MoveAsync([outer.Id], inner.Id, 0));
        await Assert.ThrowsAsync<ArgumentException>(() => Bookmarks.MoveAsync([Bookmark.BarId], outer.Id, 0));
        await Bookmarks.DeleteAsync([outer.Id, Bookmark.BarId]);
        Assert.Null(Bookmarks.Get(page.Id));
        Assert.Empty(Bookmarks.Tags);
        Assert.Equal(2, Bookmarks.All.Count);
    }

    [Fact]
    public async Task Bookmarks_are_searched_by_words_and_tags_and_duplicates_are_found()
    {
        await Bookmarks.StartAsync();
        await Bookmarks.AddAsync(Page("Cake") with { Tags = ["recipes", "Recipes"], Description = "with apples" });
        await Bookmarks.AddAsync(Page("Other") with { Address = "https://cake.example/#part" });
        Assert.Equal("Cake", Assert.Single(Bookmarks.Search("apple cak")).Title);
        Assert.Equal("Cake", Assert.Single(Bookmarks.Search("#rec")).Title);
        Assert.Equal(2, Assert.Single(Bookmarks.GetDuplicates()).Count);
        Assert.Single(Bookmarks.Tags);
        Assert.NotNull(Bookmarks.Find(new Uri("https://cake.example")));
    }

    [Fact]
    public async Task A_new_address_has_not_been_checked_yet()
    {
        await Bookmarks.StartAsync();
        var page = await Bookmarks.AddAsync(Page("A"));
        await Bookmarks.SetHealthAsync(new Dictionary<long, LinkHealth> { [page.Id] = LinkHealth.Missing });
        await Bookmarks.UpdateAsync(Bookmarks.Get(page.Id)! with { Title = "New" });
        Assert.Equal(LinkHealth.Missing, Bookmarks.Get(page.Id)!.Health);
        await Bookmarks.UpdateAsync(Bookmarks.Get(page.Id)! with { Address = "https://new.example/" });
        Assert.Equal(LinkHealth.Unknown, Bookmarks.Get(page.Id)!.Health);
    }

    [Fact]
    public async Task Sorting_puts_folders_first()
    {
        await Bookmarks.StartAsync();
        await Bookmarks.AddAsync(Page("b"));
        await Bookmarks.AddAsync(Page("A"));
        await Bookmarks.AddAsync(new Bookmark { ParentId = Bookmark.BarId, IsFolder = true, Title = "Z" });
        await Bookmarks.SortAsync(Bookmark.BarId, BookmarkOrder.Title);
        Assert.Equal(["Z", "A", "b"], TitlesIn(Bookmark.BarId));
    }

    [Fact]
    public async Task Exported_bookmarks_come_back_as_they_were()
    {
        await Bookmarks.StartAsync();
        var folder = await Bookmarks.AddAsync(new Bookmark { ParentId = Bookmark.BarId, IsFolder = true, Title = "A & <B>" });
        await Bookmarks.AddAsync(Page("Page", folder.Id) with { Title = "\"Quotes\" ąę", Address = "https://a.example/?x=1&y=2", Tags = ["one", "two"], Description = "Line" });
        await Bookmarks.AddAsync(Page("Last"));
        await Bookmarks.AddAsync(Page("Else", Bookmark.OtherId));
        var nodes = BookmarkHtml.Read(BookmarkHtml.Write(Bookmarks.GetChildren(1), Bookmarks.GetChildren(2), Bookmarks.GetChildren));
        Assert.Equal(2, nodes.Count);
        Assert.True(nodes[0].IsBar);
        Assert.Equal(["A & <B>", "Last"], nodes[0].Children.Select(n => n.Title));
        var page = Assert.Single(nodes[0].Children[0].Children);
        Assert.Equal(("\"Quotes\" ąę", "https://a.example/?x=1&y=2", "Line"), (page.Title, page.Address, page.Description));
        Assert.Equal(["one", "two"], page.Tags);
        Assert.Equal(Time.Now, page.AddedAt);
        Assert.Equal(3, await Bookmarks.ImportAsync(nodes, Bookmark.OtherId));
    }

    [Fact]
    public async Task The_reading_list_keeps_text_and_adding_again_marks_unread()
    {
        await Reading.StartAsync();
        var article = new Article("T", "", [new(ArticleBlockKind.Paragraph, new string('a', 300))]);
        var item = await Reading.AddAsync(new Uri("https://a.example/x#part"), "T", article);
        Assert.True(item.HasArticle);
        Assert.Equal(240, item.Excerpt.Length);
        await Reading.SetReadAsync(item.Id, true);
        Assert.NotNull(Reading.Items[0].ReadAt);
        item = await Reading.AddAsync(new Uri("https://a.example/x"), "New", null);
        Assert.Equal(("New", true, null), (item.Title, item.HasArticle, item.ReadAt));
        Assert.Equal(article.Blocks, (await Reading.GetArticleAsync(item.Id))!.Blocks);
        await Assert.ThrowsAsync<ArgumentException>(() => Reading.AddAsync(new Uri("file:///c:/x"), "", null));
        await Reading.DeleteAsync([item.Id]);
        Assert.Empty(Reading.Items);
    }
}

public class LibraryFileTests
{
    [Fact]
    public void Bookmark_files_of_other_browsers_are_read_and_scripts_are_left_out()
    {
        var nodes = BookmarkHtml.Read("""
            <!DOCTYPE NETSCAPE-Bookmark-file-1>
            <TITLE>Bookmarks</TITLE><H1>Bookmarks</H1>
            <dl><p>
                <dt><h3 add_date="1700000000" personal_toolbar_folder="true">Bar</h3>
                <dl><p>
                    <dt><a href="https://a.example/" ICON="data:image/png;base64,xx">A <b>bold</b></a>
                    <dt><a href="javascript:alert(1)">Bad</a>
                    <dd>Not for A
                    <dt><h3>Empty</h3><dl><p></dl><p>
                </dl><p>
                <dt><a href=https://b.example/>B</a>
            </dl>
            """);
        Assert.Equal(["Bar", "B"], nodes.Select(n => n.Title));
        Assert.Equal(["A bold", "Empty"], nodes[0].Children.Select(n => n.Title));
        Assert.Equal("", nodes[0].Children[0].Description);
        Assert.Equal(2023, nodes[0].AddedAt!.Value.Year);
    }

    [Theory, InlineData(""), InlineData("no tags"), InlineData("<DL><DL></DL></DL></DL></DL>"), InlineData("<A HREF=\"https://a.example/"), InlineData("<H3>")]
    public void Broken_bookmark_files_hold_nothing(string text) => Assert.Empty(BookmarkHtml.Read(text));

    [Fact]
    public void Deeply_nested_folders_do_not_end_eweb()
    {
        var nodes = BookmarkHtml.Read(string.Concat(Enumerable.Repeat("<H3>F</H3><DL>", 20_000)) + "<A HREF=\"https://a.example/\">A</A>");
        var depth = 0;
        for (var node = nodes[0]; node.IsFolder && node.Children.Count > 0; node = node.Children[0]) depth++;
        Assert.InRange(depth, 10, 60);
    }

    [Fact]
    public void Session_files_round_trip_and_lose_dangerous_addresses()
    {
        var state = new SessionState([new SavedWindow([new TabState("https://a.example/", "A") { IsPinned = true }, new TabState("file:///c:/secret", "F"), new TabState("javascript:alert(1)", "J")], 9)]);
        var (name, read) = SessionFile.Read(SessionFile.Write("Work", state))!.Value;
        Assert.Equal("Work", name);
        var tab = Assert.Single(Assert.Single(read.Windows).Tabs);
        Assert.Equal(("https://a.example/", true), (tab.Address, tab.IsPinned));
        Assert.Equal(0, read.Windows[0].ActiveTab);
    }

    [Theory, InlineData("{}"), InlineData("no"), InlineData("[]"), InlineData("{\"Format\":\"eWeb session\",\"Version\":1,\"State\":{\"Windows\":[null]}}"), InlineData("{\"Format\":\"eWeb session\",\"Version\":2,\"State\":{\"Windows\":[]}}")]
    public void Other_files_are_not_sessions(string json) => Assert.Null(SessionFile.Read(json));

    [Theory]
    [InlineData("report.pdf", "application/pdf", "http://a.example/", null)]
    [InlineData("setup.exe", "application/octet-stream", "https://a.example/", "can run code")]
    [InlineData("invoice.pdf.exe", "application/octet-stream", "https://a.example/", "calls itself .pdf")]
    [InlineData("cat.scr", "image/png", "https://a.example/", "calls this file image/png")]
    [InlineData("setup.exe", "", "http://a.example/", "others can change")]
    public void Suspicious_downloads_are_named(string name, string type, string address, string? expected)
    {
        var warning = DownloadSafety.Inspect(name, type, new Uri(address));
        if (expected is null) Assert.Null(warning);
        else Assert.Contains(expected, warning);
    }

    [Theory, InlineData("a/b\\c:d.txt", "abcd.txt"), InlineData("photo\u202Egnp.exe", "photognp.exe"), InlineData(" name. ", "name"), InlineData("...", "download")]
    public void File_names_are_cleaned(string name, string expected) => Assert.Equal(expected, DownloadSafety.CleanFileName(name));

    private static Article? ParseArticle(string json)
    {
        using var document = JsonDocument.Parse(json);
        return ArticleReader.Parse(document.RootElement);
    }

    [Fact]
    public void Articles_are_checked_before_they_are_used()
    {
        var text = new string('a', 300);
        var article = ParseArticle($$"""{"title":"T","byline":5,"blocks":[[1,"H"],[0,"{{text}}"]]}""")!;
        Assert.Equal(("T", "", 2), (article.Title, article.Byline, article.Blocks.Count));
        Assert.Null(ParseArticle("null"));
        Assert.Null(ParseArticle("""{"blocks":[[0,"too short"]]}"""));
        Assert.Null(ParseArticle($$"""{"blocks":[[9,"{{text}}"]]}"""));
        Assert.Null(ParseArticle($$"""{"blocks":[["x","{{text}}"]]}"""));
    }

    [Fact]
    public async Task Links_are_judged_by_what_the_server_says()
    {
        using var checker = new LinkChecker(new Server());
        var found = new Dictionary<string, LinkHealth>();
        await checker.CheckAsync([.. new[] { "good", "gone", "headless", "private", "offline" }.Select(h => new Uri($"https://{h}.example/"))], (a, h) => { lock (found) found[a.Host.Split('.')[0]] = h; }, TestContext.Current.CancellationToken);
        Assert.Equal((LinkHealth.Good, LinkHealth.Missing, LinkHealth.Good, LinkHealth.Good, LinkHealth.Unreachable), (found["good"], found["gone"], found["headless"], found["private"], found["offline"]));
    }

    private sealed class Server : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => request.RequestUri!.Host.Split('.')[0] switch
        {
            "offline" => throw new HttpRequestException("No such host"),
            "gone" => Answer(HttpStatusCode.NotFound),
            "headless" when request.Method == HttpMethod.Head => Answer(HttpStatusCode.NotFound),
            "private" => Answer(HttpStatusCode.Forbidden),
            _ => Answer(HttpStatusCode.OK),
        };

        private static Task<HttpResponseMessage> Answer(HttpStatusCode status) => Task.FromResult(new HttpResponseMessage(status));
    }
}

internal sealed class FakeTransfer : ITransfer
{
    public event EventHandler? Changed;
    public TransferState State { get; set; } = TransferState.Running;
    public long Received { get; set; }
    public long? Total { get; set; } = 100;
    public bool CanResume { get; set; }
    public string Problem { get; set; } = "";
    public void Pause() => Set(TransferState.Paused);
    public void Resume() => Set(TransferState.Running);
    public void Cancel() => Set(TransferState.Cancelled);

    public void Set(TransferState state, long? received = null)
    {
        (State, Received) = (state, received ?? Received);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

public class DownloadServiceTests : ShellTest
{
    private readonly List<FakeTransfer> _transfers = [];
    private readonly List<string?> _decisions = [];
    private string Folder => Path.Combine(Paths.Root, "downloads");
    private IDownloadService Service => Context.Downloads;

    private DownloadItem Offer(string name, bool isPrivate = false)
    {
        _ = Context;
        Engine.Offer(new DownloadOffer(new Uri("https://a.example/" + Uri.EscapeDataString(name)), null, Path.Combine(Folder, name), "", 100, isPrivate, path =>
        {
            _decisions.Add(path);
            if (path is null) return null;
            _transfers.Add(new FakeTransfer());
            return _transfers[^1];
        }));
        return Service.Items[0];
    }

    private async Task<List<DownloadItem>> StoredAsync()
    {
        await Service.StopAsync();
        return [.. await new DownloadStore(Database).GetAsync()];
    }

    [Fact]
    public async Task A_finished_download_is_remembered()
    {
        var item = Offer("a.txt");
        Assert.Equal(DownloadState.Running, item.State);
        _transfers[0].Set(TransferState.Completed, 120);
        Assert.Equal((DownloadState.Completed, 120L), (item.State, item.Total));
        var stored = Assert.Single(await StoredAsync());
        Assert.Equal((DownloadState.Completed, "a.txt"), (stored.State, stored.FileName));
    }

    [Fact]
    public void Nothing_is_overwritten()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, "a.txt"), "");
        Assert.Equal("a (1).txt", Offer("a.txt").FileName);
        Assert.Equal("a (2).txt", Offer("a.txt").FileName);
    }

    [Fact]
    public void Programs_wait_for_an_answer()
    {
        var item = Offer("setup.exe");
        Assert.Equal(DownloadState.Asking, item.State);
        Assert.Empty(_decisions);
        Service.Keep(item);
        Assert.Equal(DownloadState.Running, item.State);
        var refused = Offer("other.exe");
        Service.Cancel(refused);
        Assert.Equal(DownloadState.Cancelled, refused.State);
        Assert.Null(_decisions[^1]);
    }

    [Fact]
    public void Only_so_many_run_at_once_and_the_next_one_follows()
    {
        Context.Settings.Set(BrowserSettings.ParallelDownloads, 1);
        var first = Offer("a.txt");
        var second = Offer("b.txt");
        Assert.Equal((DownloadState.Running, DownloadState.Queued), (first.State, second.State));
        Assert.Equal(TransferState.Paused, _transfers[1].State);
        _transfers[0].Set(TransferState.Completed, 100);
        Assert.Equal(DownloadState.Running, second.State);
        Assert.Equal(TransferState.Running, _transfers[1].State);
        Service.Pause(second);
        Assert.Equal(DownloadState.Paused, second.State);
        Service.Resume(second);
        Assert.Equal(DownloadState.Running, second.State);
    }

    [Fact]
    public async Task Failures_can_be_resumed_or_retried()
    {
        var item = Offer("a.txt");
        (_transfers[0].CanResume, _transfers[0].Problem) = (true, "The connection was lost.");
        _transfers[0].Set(TransferState.Interrupted, 50);
        Assert.Equal((DownloadState.Failed, "The connection was lost.", true), (item.State, item.Problem, item.CanResume));
        Service.Resume(item);
        Assert.Equal((DownloadState.Running, ""), (item.State, item.Problem));
        Service.Cancel(item);
        Assert.True(item.CanRetry);
        await Service.RetryAsync(item);
        Assert.Equal(item.Address, Assert.Single(Engine.Downloads).Address);
        Assert.Empty(Service.Items);
    }

    [Fact]
    public async Task Private_downloads_leave_nothing_behind()
    {
        Offer("secret.txt", isPrivate: true);
        Service.ForgetPrivate();
        Assert.Empty(Service.Items);
        Assert.Equal(TransferState.Cancelled, _transfers[0].State);
        Assert.Empty(await StoredAsync());
    }

    [Fact]
    public async Task Closing_stops_everything_and_says_so_next_time()
    {
        Offer("a.txt");
        var stored = Assert.Single(await StoredAsync());
        Assert.Equal((DownloadState.Failed, "eWeb was closed."), (stored.State, stored.Problem));
        Assert.Equal(TransferState.Cancelled, _transfers[0].State);
    }

    [Fact]
    public void The_place_can_be_asked_for_and_files_can_be_sorted()
    {
        Context.Settings.Set(BrowserSettings.SortDownloads, true);
        Assert.Equal(Path.Combine(Folder, "Pictures", "a.png"), Offer("a.png").Path);
        Context.Settings.Set(BrowserSettings.DownloadQuestion, DownloadQuestion.Place);
        Service.ChoosePath = _ => null;
        Assert.Equal(DownloadState.Cancelled, Offer("b.png").State);
        var own = Path.Combine(Folder, "own", "c.png");
        Service.ChoosePath = _ => own;
        Assert.Equal((own, DownloadState.Running), (Offer("c.png").Path, Service.Items[0].State));
        Assert.Equal(own, _decisions[^1]);
    }

    [Fact]
    public void Private_and_ordinary_windows_show_their_own_downloads()
    {
        var other = NewWindow(isPrivate: true);
        Offer("a.txt");
        Offer("b.txt", isPrivate: true);
        Assert.Equal("a.txt", Assert.Single(Window.Downloads.List.Rows).Name);
        Assert.Equal("b.txt", Assert.Single(other.Downloads.List.Rows).Name);
        Assert.True(Window.Downloads.IsShown);
        Assert.Equal(1, Window.Downloads.List.ActiveCount);
    }

    [Fact]
    public void A_tab_that_only_fetched_a_file_closes_by_itself()
    {
        OpenPage("https://a.example/");
        Window.NewTab(new Uri("https://a.example/file.zip"), activate: false);
        Window.Activate(Window.Tabs[^1]);
        Engine.Views[^1].BecomeDownload();
        Assert.Single(Window.Tabs);
        Window.NewTab();
        OpenPage("https://a.example/file.zip").BecomeDownload();
        Assert.Equal(2, Window.Tabs.Count);
        Assert.Equal(TabViewModel.NewTabAddress, Window.ActiveTab.Address);
    }
}

public class LibraryPageTests : ShellTest
{
    private T OpenInternal<T>(string name) where T : class
    {
        Window.OpenInternal(name);
        return Assert.IsType<T>(Window.ActiveTab.Element);
    }

    [Fact]
    public async Task The_star_adds_a_bookmark_at_once_and_can_take_it_back()
    {
        await Context.Bookmarks.StartAsync();
        Assert.False(Window.Star.IsShown);
        var view = OpenPage("https://a.example/");
        view.Title = "A";
        view.Change(new Uri("https://a.example/"));
        Assert.True(Window.Star.IsShown);
        await Window.Star.OpenAsync();
        Assert.True(Window.Star.IsBookmarked);
        Assert.Equal("A", Assert.Single(Window.BookmarkBar.Items).Title);
        Window.Star.Editor.Tags = "#one, two; one";
        Window.Star.Editor.FolderId = Bookmark.OtherId;
        await Window.Star.DoneCommand.ExecuteAsync(null);
        var stored = Assert.Single(Context.Bookmarks.GetChildren(Bookmark.OtherId));
        Assert.Equal(["one", "two"], stored.Tags);
        await Window.Star.OpenAsync();
        await Window.Star.RemoveCommand.ExecuteAsync(null);
        Assert.False(Window.Star.IsBookmarked);
    }

    [Fact]
    public async Task The_bookmarks_page_edits_searches_and_deletes()
    {
        await Context.Bookmarks.StartAsync();
        var page = OpenInternal<BookmarksViewModel>("bookmarks");
        Dialogs.Texts.Enqueue("Folder");
        await page.AddFolderCommand.ExecuteAsync(null);
        page.ShowFolder(Context.Bookmarks.GetChildren(Bookmark.BarId)[0].Id);
        Dialogs.Texts.Enqueue("a.example");
        await page.AddBookmarkCommand.ExecuteAsync(null);
        Assert.True(page.IsEditing);
        page.Editor.Title = "Apples";
        page.Editor.Address = "not an address";
        await page.SaveCommand.ExecuteAsync(null);
        Assert.True(page.IsEditing);
        Assert.NotEqual("", page.Editor.Error);
        page.Editor.Address = "https://apples.example/";
        await page.SaveCommand.ExecuteAsync(null);
        Assert.False(page.IsEditing);
        page.Query = "apples";
        Assert.Contains("in Folder", Assert.Single(page.Rows).Detail);
        page.ShowFolder(Bookmark.BarId);
        Dialogs.Confirmations.Enqueue(false);
        await page.DeleteAsync(page.Rows);
        Assert.Single(page.Rows);
        Dialogs.Confirmations.Enqueue(true);
        await page.DeleteAsync(page.Rows);
        Assert.Empty(page.Rows);
    }

    [Fact]
    public async Task Broken_links_are_listed_after_a_check()
    {
        await Context.Bookmarks.StartAsync();
        await Context.Bookmarks.AddAsync(new Bookmark { Title = "Good", Address = "https://good.example/" });
        await Context.Bookmarks.AddAsync(new Bookmark { Title = "Gone", Address = "https://gone.example/" });
        Links.Answers["gone.example"] = LinkHealth.Missing;
        var page = OpenInternal<BookmarksViewModel>("bookmarks");
        Dialogs.Confirmations.Enqueue(true);
        await page.CheckLinksCommand.ExecuteAsync(null);
        Assert.Equal("Broken links", page.Heading);
        Assert.Equal("Gone", Assert.Single(page.Rows).Title);
        Assert.Contains("1 did not", page.Message);
    }

    [Fact]
    public async Task Bookmarks_can_be_exported_and_imported()
    {
        await Context.Bookmarks.StartAsync();
        await Context.Bookmarks.AddAsync(new Bookmark { ParentId = Bookmark.BarId, Title = "A", Address = "https://a.example/" });
        var page = OpenInternal<BookmarksViewModel>("bookmarks");
        var file = Path.Combine(Paths.Root, "bookmarks.html");
        Dialogs.Files.Enqueue(file);
        await page.ExportCommand.ExecuteAsync(null);
        await Context.Bookmarks.DeleteAsync([Context.Bookmarks.GetChildren(Bookmark.BarId)[0].Id]);
        Dialogs.Files.Enqueue(file);
        await page.ImportCommand.ExecuteAsync(null);
        Assert.Equal("A", Assert.Single(Context.Bookmarks.GetChildren(Bookmark.BarId)).Title);
    }

    [Fact]
    public async Task The_history_page_shows_filters_and_deletes_visits()
    {
        Time.Now = DateTimeOffset.UtcNow;
        await Context.History.RecordVisitAsync(new Uri("https://a.example/"), "A");
        await Context.History.RecordVisitAsync(new Uri("https://b.example/"), "B");
        var page = OpenInternal<HistoryViewModel>("history");
        await page.Loaded;
        Assert.Equal(["B", "A"], Assert.Single(page.Days).Rows.Select(r => r.Title));
        page.ShowOnlyCommand.Execute("a.example");
        await page.Loaded;
        Assert.Equal("A", Assert.Single(Assert.Single(page.Days).Rows).Title);
        Dialogs.Confirmations.Enqueue(true);
        await page.DeleteShownCommand.ExecuteAsync(null);
        await page.Loaded;
        Assert.Equal("B", Assert.Single(Assert.Single(page.Days).Rows).Title);
        page.Period = "Chosen days";
        page.From = "31.01.2026";
        await page.Loaded;
        Assert.Empty(page.Days);
        Assert.StartsWith("Enter days", page.EmptyText);
        page.From = "2026-01-01";
        await page.Loaded;
        Assert.Single(page.Days);
    }

    [Fact]
    public async Task Sessions_can_be_saved_exported_imported_and_opened()
    {
        OpenPage("https://a.example/");
        var page = OpenInternal<HistoryViewModel>("history");
        page.Show(HistoryViewModel.Sessions);
        Dialogs.Texts.Enqueue("Work");
        await page.SaveSessionCommand.ExecuteAsync(null);
        await page.Loaded;
        var row = Assert.Single(page.SessionRows);
        var file = Path.Combine(Paths.Root, "session.json");
        Dialogs.Files.Enqueue(file);
        await page.ExportSessionCommand.ExecuteAsync(row);
        Dialogs.Confirmations.Enqueue(true);
        await page.DeleteSessionCommand.ExecuteAsync(row);
        Dialogs.Files.Enqueue(file);
        await page.ImportSessionCommand.ExecuteAsync(null);
        await page.Loaded;
        page.RestoreSessionCommand.Execute(Assert.Single(page.SessionRows));
        Assert.Contains(Assert.Single(Shell.Opened).State!.Tabs, t => t.Address == "https://a.example/");
    }

    [Fact]
    public async Task Clearing_data_deletes_what_was_chosen()
    {
        Time.Now = DateTimeOffset.UtcNow;
        await Context.History.RecordVisitAsync(new Uri("https://a.example/"), "A");
        var page = OpenInternal<ClearDataViewModel>("cleardata");
        page.Cookies = true;
        page.Cache = false;
        await page.ClearCommand.ExecuteAsync(null);
        Assert.Equal("Done.", page.Message);
        Assert.Empty(await Context.History.GetVisitsAsync(new()));
        Assert.Equal(BrowsingData.Cookies | BrowsingData.SiteStorage, Engine.Data.ClearedKinds);
    }

    [Fact]
    public async Task Pages_are_saved_for_later_with_their_text()
    {
        await Context.ReadingList.StartAsync();
        var view = OpenPage("https://a.example/story");
        view.Article = new Article("Story", "Somebody", [new(ArticleBlockKind.Paragraph, "Once upon a time")]);
        await Window.ReadLaterAsync();
        var page = OpenInternal<ReadingListViewModel>("reading");
        var row = Assert.Single(page.Rows);
        Assert.True(row.HasArticle);
        await page.OpenTextCommand.ExecuteAsync(row);
        var reader = Assert.IsType<ReaderViewModel>(Window.ActiveTab.Element);
        Assert.Equal(("Story", "a.example", "Story"), (reader.Article!.Title, reader.Host, Window.ActiveTab.Title));
        Assert.Empty(page.Rows);
        var size = reader.TextSize;
        reader.ChangeSizeCommand.Execute("1");
        Assert.Equal(size + 1, reader.TextSize);
    }

    [Theory, InlineData("eweb://reader?page=javascript%3Aalert(1)"), InlineData("eweb://reader?page=file%3A%2F%2F%2Fc%3A%2Fx"), InlineData("eweb://reader")]
    public void The_reader_only_leads_to_web_pages(string address) => Assert.Null(ReaderViewModel.ReadSource(new Uri(address)));

    [Fact]
    public async Task Suggestions_contain_bookmarks_once()
    {
        await Context.Bookmarks.StartAsync();
        await Context.Bookmarks.AddAsync(new Bookmark { Title = "Apples", Address = "https://apples.example/" });
        await Context.History.RecordVisitAsync(new Uri("https://apples.example/"), "Apples");
        await Window.Omnibox.SuggestAsync("apples");
        Assert.Single(Window.Omnibox.Suggestions, s => s.Fill == "https://apples.example/");
    }

    [Fact]
    public async Task The_side_panel_lists_bookmarks_and_the_bar_follows_its_setting()
    {
        await Context.Bookmarks.StartAsync();
        await Context.Bookmarks.AddAsync(new Bookmark { ParentId = Bookmark.BarId, Title = "Apples", Address = "https://apples.example/" });
        Window.Side.Toggle();
        Assert.True(Window.Side.IsOpen);
        Assert.Contains(Window.Side.Entries, e => e.Title == "Apples");
        Window.Side.Toggle();
        Assert.False(Window.Side.IsOpen);
        var before = Window.BookmarkBar.IsShown;
        Window.ToggleBookmarkBar();
        Assert.NotEqual(before, Window.BookmarkBar.IsShown);
    }
}

using System.IO;
using System.Text.Json;
using System.Windows;
using eWeb.Core;
using eWeb.Privacy;
using eWeb.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Xunit;

namespace eWeb.IntegrationTests;

/// <summary>Passwords, permissions and cookies with the real engine. Clicks and typing go through Chromium's own input, so pages see real events.</summary>
public sealed class SiteControlTests(BrowserHarness harness) : IClassFixture<BrowserHarness>, IDisposable
{
    private const string LoginForm = """
        <title>Login</title><style>input, button { display: block; width: 200px; height: 30px; margin: 10px }</style>
        <form id=f action="/done" method=post><input id=u name=login><input id=p type=password name=pass><button id=b>Sign in</button></form>
        <script>f.onsubmit = e => { e.preventDefault(); document.title = 'sent ' + u.value + ' ' + p.value }</script>
        """;

    private static readonly Dictionary<FieldKind, string> Login = new() { [FieldKind.UserName] = "anna", [FieldKind.Password] = "s3cret" };

    private readonly LocalSite _site = new();

    public void Dispose() => _site.Dispose();

    private string Origin => SiteOrigin.Of(_site.BaseAddress)!;

    private static CoreWebView2 CoreOf(BrowserHarness.TestPage page) => ((WebView2)page.View.Element).CoreWebView2;

    private static async Task<string> EvaluateAsync(BrowserHarness.TestPage page, string script) => JsonSerializer.Deserialize<JsonElement>(await CoreOf(page).ExecuteScriptAsync(script)).ToString();

    private static async Task ClickAsync(BrowserHarness.TestPage page, string id)
    {
        var at = (await EvaluateAsync(page, $"(() => {{ const b = document.getElementById('{id}').getBoundingClientRect(); return (b.x + b.width / 2) + ' ' + (b.y + b.height / 2) }})()")).Split(' ');
        foreach (var type in new[] { "mousePressed", "mouseReleased" })
            await CoreOf(page).CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $$"""{"type":"{{type}}","x":{{at[0]}},"y":{{at[1]}},"button":"left","clickCount":1}""");
    }

    private static Task TypeAsync(BrowserHarness.TestPage page, string text) => CoreOf(page).CallDevToolsProtocolMethodAsync("Input.insertText", JsonSerializer.Serialize(new { text }));

    private static async Task UntilAsync(Func<bool> condition, string description)
    {
        for (var deadline = DateTime.UtcNow.AddSeconds(15); !condition(); await Task.Delay(25))
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Timed out waiting for " + description);
    }

    /// <summary>Follows what the page reports about its forms.</summary>
    private static (List<FormField?> Fields, List<SubmittedLogin> Logins, List<FormField> Forms) Watch(BrowserHarness.TestPage page)
    {
        (List<FormField?> Fields, List<SubmittedLogin> Logins, List<FormField> Forms) seen = ([], [], []);
        page.View.FieldChanged += (_, f) => seen.Fields.Add(f);
        page.View.LoginSubmitted += (_, l) => seen.Logins.Add(l);
        page.View.FormsReady += (_, f) => seen.Forms.Add(f);
        return seen;
    }

    [Fact]
    public Task A_chosen_account_is_filled_and_a_typed_one_is_reported() => harness.RunAsync(async () =>
    {
        using var page = harness.Open(_site.Add("/login", LoginForm));
        var seen = Watch(page);
        await page.TitleAsync("Login");
        await UntilAsync(() => seen.Forms.Count == 1, "the sign-in form");
        // Chromium ignores clicks until a page has been painted for the first time.
        await Task.Delay(500);
        await ClickAsync(page, "u");
        await UntilAsync(() => seen.Fields.Any(f => f is not null), "the field");
        var field = seen.Fields.Last(f => f is not null)!;
        Assert.Equal((Origin, FieldKind.UserName), (field.Origin, field.Kind));
        Assert.True(field.IsLogin);
        Assert.Equal((200, 30), ((int)field.Width, (int)field.Height));
        // Nothing has been filled so far.
        Assert.Equal("", await EvaluateAsync(page, "u.value + p.value"));

        Assert.True(await page.View.FillAsync(field, Login, submits: false));
        Assert.Equal("anna s3cret", await EvaluateAsync(page, "u.value + ' ' + p.value"));
        Assert.Equal("Login", page.View.Title);
        Assert.Empty(seen.Logins);

        await ClickAsync(page, "p");
        await TypeAsync(page, "!");
        await ClickAsync(page, "b");
        await page.TitleAsync("sent anna s3cret!");
        await UntilAsync(() => seen.Logins.Count > 0, "the login");
        Assert.Equal(new SubmittedLogin(Origin, "anna", "s3cret!"), Assert.Single(seen.Logins));
    });

    [Fact]
    public Task Signing_in_automatically_sends_the_form() => harness.RunAsync(async () =>
    {
        using var page = harness.Open(_site.Add("/login", LoginForm));
        var seen = Watch(page);
        await UntilAsync(() => seen.Forms.Count == 1, "the sign-in form");
        Assert.True(await page.View.FillAsync(seen.Forms[0], Login, submits: true));
        await page.TitleAsync("sent anna s3cret");
    });

    [Fact]
    public Task Passwords_go_to_no_other_origin_and_no_old_document() => harness.RunAsync(async () =>
    {
        using var page = harness.Open(_site.Add("/login", LoginForm));
        var seen = Watch(page);
        await UntilAsync(() => seen.Forms.Count == 1, "the sign-in form");
        var field = seen.Forms[0];
        Assert.False(await page.View.FillAsync(field with { Origin = "https://bank.example" }, Login, false));
        Assert.False(await page.View.FillAsync(field with { Origin = Origin.Replace("localhost", "127.0.0.1") }, Login, false));
        Assert.Equal("", await EvaluateAsync(page, "u.value + p.value"));

        page.View.Navigate(_site.Add("/other", LoginForm.Replace("Login", "Other")));
        await page.TitleAsync("Other");
        await UntilAsync(() => seen.Forms.Count == 2, "the second form");
        Assert.False(await page.View.FillAsync(field, Login, false));
        Assert.Equal("", await EvaluateAsync(page, "u.value + p.value"));
    });

    [Fact]
    public Task Frames_of_other_sites_and_sandboxed_frames_are_never_offered_anything() => harness.RunAsync(async () =>
    {
        _site.Add("/login", LoginForm);
        var other = _site.BaseAddress.AbsoluteUri.Replace("localhost", "127.0.0.1");
        foreach (var frame in new[] { $"<iframe id=i width=400 height=300 src='{other}login'></iframe>", "<iframe id=i width=400 height=300 sandbox='allow-scripts allow-forms' src='/login'></iframe>" })
        {
            using var page = harness.Open(_site.Add("/outer", $"<title>Outer</title><body style='margin:0'>{frame}"));
            var seen = Watch(page);
            await page.TitleAsync("Outer");
            await Task.Delay(1500);
            foreach (var type in new[] { "mousePressed", "mouseReleased" })
                await CoreOf(page).CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $$"""{"type":"{{type}}","x":60,"y":30,"button":"left","clickCount":1}""");
            await Task.Delay(500);
            Assert.DoesNotContain(seen.Fields, f => f is not null);
            Assert.Empty(seen.Forms);
        }
    });

    [Fact]
    public Task Pages_cannot_bring_up_accounts_or_see_the_helper() => harness.RunAsync(async () =>
    {
        using var page = harness.Open(_site.Add("/login", LoginForm + "<script>u.focus(); u.click(); u.dispatchEvent(new MouseEvent('click', { bubbles: true, detail: 1 }))</script>"));
        var seen = Watch(page);
        await UntilAsync(() => seen.Forms.Count == 1, "the sign-in form");
        await EvaluateAsync(page, "f.dispatchEvent(new Event('submit')); p.focus(); 1");
        await Task.Delay(500);
        Assert.DoesNotContain(seen.Fields, f => f is not null);
        Assert.Empty(seen.Logins);
        Assert.Equal("undefined undefined", await EvaluateAsync(page, "typeof eWebFormsFill + ' ' + typeof eWebFormsTurn"));
    });

    [Fact]
    public Task Addresses_fill_matching_fields_but_not_security_codes() => harness.RunAsync(async () =>
    {
        using var page = harness.Open(_site.Add("/address", """
            <title>Address</title><form><input id=a name=firstname><input id=b autocomplete="shipping family-name"><label for=c>Miasto</label><input id=c>
            <select id=d name=country><option value="">-</option><option value=DE>Niemcy</option><option value=PL>Polska</option></select><input id=e name=cvv><input id=g name=email style="display:none"></form>
            """));
        var seen = Watch(page);
        await page.TitleAsync("Address");
        await Task.Delay(300);
        await ClickAsync(page, "a");
        await UntilAsync(() => seen.Fields.Any(f => f is not null), "the field");
        var identity = new Identity(Guid.NewGuid(), "Home") { FirstName = "Anna", LastName = "Nowak", City = "Gdynia", Country = "PL", Email = "a@example.com" };
        Assert.True(await page.View.FillAsync(seen.Fields.Last(f => f is not null)!, FormValues.Of(identity), false));
        Assert.Equal("Anna|Nowak|Gdynia|PL||", await EvaluateAsync(page, "[a, b, c, d, e, g].map(f => f.value).join('|')"));
    });

    [Fact]
    public Task A_permission_is_asked_for_and_the_answer_reaches_the_page() => harness.RunAsync(async () =>
    {
        var address = _site.Add("/place", "<script>navigator.permissions.query({ name: 'notifications' }); Notification.requestPermission().then(r => document.title = r)</script>");
        using (var page = harness.Open(new Uri(address.AbsoluteUri.Replace("localhost", "127.0.0.1"))))
        {
            PermissionRequest? request = null;
            page.View.PermissionRequested += (_, r) => request = r;
            await UntilAsync(() => request is not null, "the question");
            Assert.Equal((SitePermission.Notifications, Origin.Replace("localhost", "127.0.0.1")), (request!.Kind, request.Origin));
            request.Answer(true);
            await page.TitleAsync("granted");
        }

        await harness.Permissions.SetAsync(SitePermission.Notifications, Origin, PermissionDecision.Block, isTemporary: true, isPrivate: false);
        using var blocked = harness.Open(address);
        blocked.View.PermissionRequested += (_, _) => Assert.Fail("A blocked site must not ask.");
        await blocked.TitleAsync("denied");
    });

    [Fact]
    public Task Leaving_a_page_answers_its_question_with_no() => harness.RunAsync(async () =>
    {
        using var page = harness.Open(_site.Add("/ask", "<title>Ask</title><script>navigator.geolocation.getCurrentPosition(() => {})</script>"));
        PermissionRequest? request = null;
        page.View.PermissionRequested += (_, r) => request = r;
        await UntilAsync(() => request is not null, "the question");
        page.View.Navigate(_site.Add("/next", "<title>Next</title>"));
        await page.TitleAsync("Next");
        Assert.True(request!.IsAnswered);
    });

    [Fact]
    public Task Scripts_pictures_and_popups_follow_the_decision_for_the_site() => harness.RunAsync(async () =>
    {
        var address = _site.Add("/switches", "<title>Plain</title><img src='/picture.png'><script>document.title = 'Script'; window.open('/popup')</script>");
        _site.Add("/popup", "<title>Popup</title>");
        _site.Add("/picture.png", "x");
        await harness.Permissions.SetAsync(SitePermission.JavaScript, Origin, PermissionDecision.Block, true, false);
        await harness.Permissions.SetAsync(SitePermission.Images, Origin, PermissionDecision.Block, true, false);
        using (var page = harness.Open(address))
        {
            await page.TitleAsync("Plain");
            await page.UntilAsync(v => !v.IsLoading, "the end of loading");
            Assert.Equal("Plain", page.View.Title);
            Assert.DoesNotContain("/picture.png", _site.RequestedPaths);
        }
        await harness.Permissions.ResetSiteAsync(Origin);
        await harness.Permissions.SetAsync(SitePermission.Popups, Origin, PermissionDecision.Allow, true, false);
        using (var page = harness.Open(address))
        {
            BrowserHarness.TestPage? popup = null;
            page.View.NewPageRequested += (_, r) => popup = harness.Place(r.Page);
            await page.TitleAsync("Script");
            await UntilAsync(() => popup is not null, "the popup");
            popup!.Dispose();
            await page.UntilAsync(v => !v.IsLoading, "the end of loading");
            Assert.Contains("/picture.png", _site.RequestedPaths);
        }
        await harness.Permissions.ResetSiteAsync(Origin);
    });

    [Fact]
    public Task Cookies_can_be_read_changed_and_deleted_without_a_page() => harness.RunAsync(async () =>
    {
        using (var page = harness.Open(_site.Add("/cookies", "<script>document.cookie = 'a=1; max-age=1000; samesite=strict'; document.cookie = 'b=2'; localStorage.x = 'y'.repeat(5000); document.title = 'Done'</script>")))
        {
            await page.TitleAsync("Done");
            var stored = await page.View.GetStorageAsync();
            Assert.Contains(stored, i => i is { Kind: PageStorageKind.Local, Name: "x", Value.Length: 5000 });
            await page.View.DeleteStorageAsync(stored.Single(i => i.Name == "x"));
            Assert.Equal("undefined", await EvaluateAsync(page, "typeof localStorage.x"));
        }
        using var data = await harness.Engine.OpenDataAsync();
        var cookies = (await data.GetCookiesAsync()).Where(c => c.Domain == "localhost" && c.Name is "a" or "b").ToDictionary(c => c.Name);
        Assert.Equal(("1", "Strict", false), (cookies["a"].Value, cookies["a"].SameSite, cookies["a"].Expires is null));
        Assert.Null(cookies["b"].Expires);
        await data.SetCookieAsync(cookies["a"] with { Value = "changed" });
        data.DeleteCookie(cookies["b"]);
        var after = (await data.GetCookiesAsync()).Where(c => c.Domain == "localhost" && c.Name is "a" or "b").ToList();
        Assert.Equal("changed", Assert.Single(after, c => c.Name == "a").Value);
        Assert.DoesNotContain(after, c => c.Name == "b");
        data.DeleteCookie(after[0]);
    });

    [Fact]
    public Task Clearing_storage_works_while_no_page_is_open() => harness.RunAsync(async () =>
    {
        var address = _site.Add("/db", "<script>const had = !!localStorage.k; localStorage.k = 1; caches.open('c').then(c => c.put('/x', new Response('z'.repeat(20000)))).then(() => document.title = had ? 'old' : 'new')</script>");
        // Cache storage needs a secure context, which Chromium grants to this PC.
        using (var page = harness.Open(address)) await page.TitleAsync("new");
        using (var data = await harness.Engine.OpenDataAsync())
        {
            Assert.True((await data.GetUsageAsync(Origin)).Total > 10000);
            await data.ClearStorageAsync(Origin);
        }
        using (var page = harness.Open(address)) await page.TitleAsync("new");
    });

    [Fact]
    public Task Cleaning_after_the_last_page_leaves_only_kept_sites() => harness.RunAsync(async () =>
    {
        var address = _site.Add("/visit", "<script>document.title = document.cookie + '|'; document.cookie = 'v=1; max-age=1000'</script>");
        var local = new Uri(address.AbsoluteUri.Replace("localhost", "127.0.0.1"));
        foreach (var site in new[] { address, local })
            using (var page = harness.Open(site)) await page.TitleAsync("|");

        using var database = new ProfileDatabase(new ProfilePaths(Path.Combine(harness.Paths.Root, "rules")), NullLogger<ProfileDatabase>.Instance);
        using var keeper = new SiteDataKeeper(harness.Engine, harness.Shield, new CookieRuleStore(database), harness.Settings, TimeProvider.System, NullLogger<SiteDataKeeper>.Instance);
        await keeper.SetRuleAsync("127.0.0.1", CookieRule.UntilExit);
        await keeper.CleanAsync();
        using (var page = harness.Open(local)) await page.TitleAsync("|");
        using (var page = harness.Open(address)) await page.TitleAsync("v=1|");
    });

    [Fact]
    public Task Third_party_cookies_are_blocked_when_the_setting_is_on() => harness.RunAsync(async () =>
    {
        _site.Add("/frame", "<script>document.cookie = 'third=1; max-age=1000'; parent.postMessage('[' + document.cookie + ']', '*')</script>");
        var other = _site.BaseAddress.AbsoluteUri.Replace("localhost", "127.0.0.1");
        var outer = _site.Add("/top", $"<script>onmessage = e => document.title = e.data</script><iframe src='{other}frame'></iframe>");
        harness.Settings.Set(BrowserSettings.BlockThirdPartyCookies, true);
        var paths = new ProfilePaths(Path.Combine(Path.GetTempPath(), "eweb-tests-" + Guid.NewGuid().ToString("N")));
        var engine = harness.CreateEngine(paths, new TestShield());
        try
        {
            await engine.StartAsync();
            using (var page = harness.Place(engine.CreateView(outer, isPrivate: false))) await page.TitleAsync("[]");
        }
        finally
        {
            await engine.StopAsync();
            harness.Settings.Reset(BrowserSettings.BlockThirdPartyCookies);
        }
        Directory.Delete(paths.Root, recursive: true);
    });
}

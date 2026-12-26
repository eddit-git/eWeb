using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using eWeb.Core;
using eWeb.Network;
using eWeb.UI.Pages;
using eWeb.UI.Shell;
using Xunit;

namespace eWeb.Tests;

public sealed class PageToolTests : ShellTest
{
    [Fact]
    public async Task Google_is_asked_only_after_the_user_agreed()
    {
        OpenPage("https://a.example/x?y=1&z=2");
        Dialogs.Confirmations.Enqueue(false);
        await Window.TranslateAsync();
        Assert.Single(Window.Tabs);
        Assert.Equal(TranslationProvider.None, Context.Settings.Get(BrowserSettings.Translator));

        Dialogs.Confirmations.Enqueue(true);
        Context.Settings.Set(BrowserSettings.TranslationLanguage, "pl");
        await Window.TranslateAsync();
        Assert.Equal("https://translate.google.com/translate?sl=auto&tl=pl&u=https%3A%2F%2Fa.example%2Fx%3Fy%3D1%26z%3D2", Window.ActiveTab.Address.AbsoluteUri);
        Assert.Equal(2, Dialogs.Asked.Count);
        Assert.Empty(Translations.Asked);
    }

    [Fact]
    public async Task An_own_server_translates_inside_the_page_and_back()
    {
        var view = OpenPage("https://a.example/");
        view.Texts.AddRange(Enumerable.Range(0, 90).Select(i => "text" + i));
        Context.Settings.Set(BrowserSettings.Translator, TranslationProvider.Server);
        await Window.TranslateAsync();
        Assert.Contains("LibreTranslate", Window.ActiveTab.Notice);
        Context.Settings.Set(BrowserSettings.TranslationServer, "https://t.example/");
        await Window.TranslateAsync();
        Assert.Equal([40, 40, 10], Translations.Asked.Select(a => a.Count));
        Assert.Equal("https://t.example/translate", Translations.Asked[0].Server.AbsoluteUri);
        Assert.Equal("TEXT89", view.Texts[89]);
        await Window.TranslateAsync();
        Assert.Equal("text89", view.Texts[89]);
        await Window.TranslateTextAsync("hello");
        Assert.Equal("HELLO", Window.ActiveTab.Notice);
    }

    [Theory]
    [InlineData("https://t.example", true)]
    [InlineData("http://localhost:5000", true)]
    [InlineData("http://127.0.0.1:5000/", true)]
    [InlineData("http://t.example", false)]
    [InlineData("https://user:word@t.example", false)]
    [InlineData("file:///c:/x", false)]
    public void Texts_travel_only_protected(string address, bool isAllowed) => Assert.Equal(isAllowed, Translation.ToServer(address) is not null);

    [Fact]
    public void Long_texts_are_split()
    {
        Assert.Equal([(0, 1), (1, 2), (3, 1)], Translation.Split([new string('a', 9000), "b", "c", new string('d', 3999)], 40, 4000));
        Assert.Empty(Translation.Split([]));
    }

    [Fact]
    public async Task The_translation_server_is_asked_in_its_own_language()
    {
        string? sent = null;
        using var http = new HttpClient(new Answers(request =>
        {
            sent = request;
            return request.Contains("fail", StringComparison.Ordinal) ? "{}" : """{"translatedText":["raz","dwa"]}""";
        }));
        var client = new TranslationClient(http);
        Assert.Equal(["raz", "dwa"], await client.TranslateAsync(new("https://t.example/translate"), "pl", ["one", "two"], TestContext.Current.CancellationToken));
        using var body = JsonDocument.Parse(sent!);
        Assert.Equal(("auto", "pl", 2), (body.RootElement.GetProperty("source").GetString(), body.RootElement.GetProperty("target").GetString(), body.RootElement.GetProperty("q").GetArrayLength()));
        await Assert.ThrowsAsync<TranslationException>(() => client.TranslateAsync(new("https://t.example/translate"), "pl", ["fail"], TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<TranslationException>(() => client.TranslateAsync(new("https://t.example/translate"), "pl", ["one"], TestContext.Current.CancellationToken));
    }

    private sealed class Answers(Func<string, string> answer) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            new(HttpStatusCode.OK) { Content = new StringContent(answer(await request.Content!.ReadAsStringAsync(cancellationToken))) };
    }

    [Fact]
    public async Task A_site_can_be_darkened_or_left_out()
    {
        OpenPage("https://a.example/");
        await Window.ToggleDarkAsync();
        Assert.Equal(SiteDarkness.Darkened, Context.SiteLooks.Find("a.example")!.Darkness);
        await Window.ToggleDarkAsync();
        Assert.Null(Context.SiteLooks.Find("a.example"));
        Context.Settings.Set(BrowserSettings.DarkenWebsites, true);
        await Window.ToggleDarkAsync();
        Assert.Equal(SiteDarkness.Original, Context.SiteLooks.Find("a.example")!.Darkness);
        await Window.ToggleDarkAsync();
        Assert.Null(Context.SiteLooks.Find("a.example"));
    }

    [Fact]
    public async Task Own_rules_need_the_consent_of_the_user()
    {
        OpenPage("https://a.example/");
        Window.EditLook();
        var page = Assert.IsType<LooksViewModel>(Window.ActiveTab.Element);
        Assert.Equal("a.example", page.Host);
        page.Css = "body { color: red }";
        Dialogs.Confirmations.Enqueue(false);
        await page.SaveCommand.ExecuteAsync(null);
        Assert.Empty(Context.SiteLooks.All);
        Dialogs.Confirmations.Enqueue(true);
        await page.SaveCommand.ExecuteAsync(null);
        Assert.Equal("body { color: red }", Assert.Single(page.Rows).Css);

        // Nothing new to agree to.
        page.OpenCommand.Execute(page.Rows[0]);
        page.Darkness = SiteDarkness.Darkened;
        await page.SaveCommand.ExecuteAsync(null);
        Assert.Equal(2, Dialogs.Asked.Count);
        await page.RemoveCommand.ExecuteAsync(page.Rows[0]);
        Assert.Empty(page.Rows);
    }

    [Fact]
    public void Private_windows_leave_no_site_behind()
    {
        var window = NewWindow(isPrivate: true);
        OpenPage("https://a.example/", window);
        Assert.Null(window.LookHost);
        Assert.False(BrowserCommands.Get("page.dark").CanRun(window));
    }

    [Fact]
    public void Addresses_can_be_shared()
    {
        OpenPage("https://a.example/x?utm_source=y");
        var opened = 0;
        Window.Share.Opened += (_, _) => opened++;
        Window.Share.Open();
        Assert.Equal((1, true, "https://a.example/x"), (opened, Window.Share.HasTracking, Window.Share.Address));
        Assert.NotNull(Window.Share.Code);
        Window.Share.LeavesOutTracking = false;
        Assert.Equal("https://a.example/x?utm_source=y", Window.Share.Address);
        Assert.Null(ShareViewModel.CreateCode(new string('a', 5000), 4));
        Assert.Equal("mailto:?subject=A%26B&body=https%3A%2F%2Fa.example%2F", ShareViewModel.ToMail("A&B", "https://a.example/"));
    }
}
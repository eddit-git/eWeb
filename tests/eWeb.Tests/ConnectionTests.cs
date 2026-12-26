using System.IO;
using System.Net;
using System.Text.Json.Nodes;
using eWeb.Chromium;
using eWeb.Core;
using eWeb.Network;
using eWeb.UI.Pages;
using eWeb.UI.Shell;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace eWeb.Tests;

public sealed class ConnectionTests : ShellTest
{
    private ISettingsService Settings => Context.Settings;

    [Theory]
    [InlineData("http://example.com/a?b=c", "https://example.com/a?b=c")]
    [InlineData("http://localhost/", null)]
    [InlineData("http://192.168.0.1/", null)]
    [InlineData("http://printer/", null)]
    [InlineData("http://nas.local/", null)]
    [InlineData("http://example.com:8080/", null)]
    [InlineData("https://example.com/", null)]
    public void Only_public_sites_are_tried_with_encryption(string address, string? expected) => Assert.Equal(expected, SecureUpgrade.Upgrade(new Uri(address))?.AbsoluteUri);

    [Theory]
    [InlineData("*.example.com", "http://a.example.com", true)]
    [InlineData("*.example.com", "http://example.com", false)]
    [InlineData(".example.com", "http://a.example.com", true)]
    [InlineData("example.com:8080", "http://example.com:8080", true)]
    [InlineData("example.com:8080", "http://example.com", false)]
    [InlineData("<local>", "http://printer", true)]
    [InlineData("<local>", "http://example.com", false)]
    [InlineData("192.168.0.0/16", "http://192.168.3.4", true)]
    [InlineData("192.168.0.0/16", "http://10.0.0.1", false)]
    [InlineData("", "http://127.0.0.1", true)]
    public void Exceptions_of_the_proxy_are_understood(string rules, string address, bool isBypassed)
    {
        Assert.True(ProxyBypass.IsValid(rules));
        Assert.Equal(isBypassed, ProxyBypass.Matches(rules, new Uri(address)));
    }

    [Theory]
    [InlineData("a\" --no-sandbox")]
    [InlineData("<script>")]
    public void Exceptions_cannot_carry_anything_else(string text) => Assert.False(ProxyBypass.IsValid(text));

    [Theory]
    [InlineData("https://dns.example/dns-query", true)]
    [InlineData("http://dns.example/dns-query", false)]
    [InlineData("https://dns.example/dns-query{?dns}", false)]
    [InlineData("https://a b/", false)]
    [InlineData("", false)]
    public void Servers_for_names_need_https(string address, bool isGood) => Assert.Equal(isGood, SecureDns.IsServer(address));

    [Fact]
    public void Own_requests_take_the_same_way_as_pages()
    {
        Settings.Set(BrowserSettings.ProxyMode, ProxyMode.Custom);
        Settings.Set(BrowserSettings.ProxyAddress, "socks5://10.0.0.1:1080");
        Settings.Set(BrowserSettings.ProxyBypass, "*.direct.example");
        var signIn = new ProxySignIn { Account = new NetworkCredential("a", "b") };
        IWebProxy proxy = new ProfileProxy(Settings, signIn);
        Assert.Equal("socks5://10.0.0.1:1080/", proxy.GetProxy(new Uri("https://example.com"))!.AbsoluteUri);
        Assert.True(proxy.IsBypassed(new Uri("https://x.direct.example")));
        Assert.Equal("a", proxy.Credentials!.GetCredential(new Uri("http://10.0.0.1"), "Basic")!.UserName);
        Settings.Set(BrowserSettings.ProxyMode, ProxyMode.None);
        Assert.Null(new ProfileProxy(Settings, signIn).GetProxy(new Uri("https://example.com")));
    }

    [Fact]
    public void A_broken_proxy_script_does_not_let_requests_out()
    {
        Settings.Set(BrowserSettings.ProxyMode, ProxyMode.Script);
        Settings.Set(BrowserSettings.ProxyScript, "http://127.0.0.1:1/proxy.pac");
        Assert.Equal("http://127.0.0.1:1/", new ProfileProxy(Settings, new ProxySignIn()).GetProxy(new Uri("https://example.com"))!.AbsoluteUri);
        Assert.Equal("http://a/", ProfileProxy.ParseAnswer("a:80;b:81")!.AbsoluteUri);
        Assert.Null(ProfileProxy.ParseAnswer(null));
    }

    [Fact]
    public void Dns_questions_and_answers_have_the_right_form()
    {
        Assert.Equal("00000100000100000000000003777777076578616D706C6503636F6D0000010001", Convert.ToHexString(DnsMessage.CreateQuery("www.example.com", DnsMessage.AddressV4)));
        // An alias, followed by the address. Both names point back into the question.
        var answer = Convert.FromHexString("00008180000100020000000003777777076578616D706C6503636F6D0000010001" + "C00C000500010000003C0002C010" + "C010000100010000003C00045DB8D822");
        Assert.Equal("93.184.216.34", Assert.Single(DnsMessage.ReadAddresses(answer)).ToString());
        Assert.Throws<FormatException>(() => DnsMessage.ReadAddresses(answer.AsSpan(0, 50)));
        Assert.Throws<FormatException>(() => DnsMessage.ReadAddresses(DnsMessage.CreateQuery("a.example", DnsMessage.AddressV4)));
    }

    [Fact]
    public void Preferences_of_the_engine_keep_everything_else()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var path = Path.Combine(folder, "EBWebView", "Local State");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, """{"os_crypt":{"encrypted_key":"abc"}}""");
            Settings.Set(BrowserSettings.SecureDns, SecureDnsMode.Only);
            EnginePreferences.Apply(folder, Settings, NullLogger.Instance);
            var state = JsonNode.Parse(File.ReadAllText(path))!;
            Assert.Equal(("abc", "secure", Settings.Get(BrowserSettings.SecureDnsServer)), ((string)state["os_crypt"]!["encrypted_key"]!, (string)state["dns_over_https"]!["mode"]!, (string)state["dns_over_https"]!["templates"]!));

            Settings.Reset(BrowserSettings.SecureDns);
            EnginePreferences.Apply(folder, Settings, NullLogger.Instance);
            Assert.Null(JsonNode.Parse(File.ReadAllText(path))!["dns_over_https"]);

            // A file that cannot be read completely may hold the key of the cookies, so it stays as it is.
            File.WriteAllText(path, "{\"os_crypt\":");
            Settings.Set(BrowserSettings.SecureDns, SecureDnsMode.Off);
            EnginePreferences.Apply(folder, Settings, NullLogger.Instance);
            Assert.Equal("{\"os_crypt\":", File.ReadAllText(path));
        }
        finally { Directory.Delete(folder, true); }
    }

    private NetworkViewModel OpenNetwork()
    {
        Window.OpenInternal("network");
        return Assert.IsType<NetworkViewModel>(Window.ActiveTab.Element);
    }

    [Fact]
    public void A_preset_is_explained_applied_and_taken_back()
    {
        var page = OpenNetwork();
        Assert.Equal("Default", Assert.Single(page.Presets, p => p.IsUsed).Preset.Name);
        Assert.False(page.NeedsRestart);
        foreach (var preset in NetworkPreset.All.Skip(1))
        {
            Dialogs.Confirmations.Enqueue(true);
            page.UsePresetCommand.Execute(page.Presets.First(p => p.Preset == preset));
            Assert.Equal(preset, Assert.Single(page.Presets, p => p.IsUsed).Preset);
            Assert.True(page.NeedsRestart);
        }
        Dialogs.Confirmations.Enqueue(true);
        page.UsePresetCommand.Execute(page.Presets[0]);
        Assert.False(page.NeedsRestart);
        page.RestartCommand.Execute(null);
        Assert.Equal(1, Shell.Restarts);
    }

    [Fact]
    public async Task Servers_tests_and_use_are_shown()
    {
        var page = OpenNetwork();
        page.UseServerCommand.Execute(page.Servers[1]);
        Assert.Equal((SecureDnsMode.Prefer, page.Servers[1].Provider.Address), (Settings.Get(BrowserSettings.SecureDns), Settings.Get(BrowserSettings.SecureDnsServer)));
        Assert.True(page.Servers[1].IsUsed);

        page.Address = "not a site";
        await page.TestCommand.ExecuteAsync(null);
        Assert.NotEqual("", page.Error);
        page.Address = "example.com";
        await page.TestCommand.ExecuteAsync(null);
        Assert.Single(page.Steps);
        Assert.Equal("example.com", Assert.Single(Connections.Asked).Host);

        Engine.Usage.Add("https://a.example/1", 1000);
        Engine.Usage.Add("https://a.example/2", 500);
        Engine.Usage.Add("https://b.example/", 10);
        page = OpenNetwork();
        Window.ActiveTab.Reload(false);
        page = (NetworkViewModel)Window.ActiveTab.Element!;
        Assert.Equal(["a.example", "b.example"], page.Usage.Select(u => u.Host));
    }

    [Fact]
    public void A_question_for_a_password_waits_until_the_page_is_seen()
    {
        var view = OpenPage("https://a.example");
        var tab = Window.ActiveTab;
        Window.NewTab();
        (string?, string?)? answer = null;
        view.AskToSignIn(new SignInRequest(new Uri("https://a.example/"), false, (name, password) => answer = (name, password)));
        Assert.Null(answer);
        Dialogs.Accounts.Enqueue(("me", "secret"));
        Window.Activate(tab);
        Assert.Equal(("me", "secret"), answer);
        Dialogs.Accounts.Enqueue(null);
        view.AskToSignIn(new SignInRequest(new Uri("https://a.example/"), false, (name, password) => answer = (name, password)));
        Assert.Equal((null, null), answer);
    }

    [Fact]
    public void A_site_without_encryption_can_be_opened_after_a_warning()
    {
        var view = OpenPage("http://a.example");
        view.Raise(new PageNotice(PageNoticeKind.EncryptionUnavailable, "No encryption.", new Uri("http://a.example")));
        Assert.Equal((TabContent.Problem, true), (Window.ActiveTab.Content, Window.ActiveTab.CanOpenPlain));
        Window.ActiveTab.OpenWithoutEncryption();
        Assert.Equal(TabContent.Page, Window.ActiveTab.Content);
        Assert.Equal("http://a.example/", Assert.Single(view.OpenedPlain).AbsoluteUri);
    }
}
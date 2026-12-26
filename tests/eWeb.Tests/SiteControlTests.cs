using eWeb.Core;
using eWeb.Privacy;
using eWeb.Storage;
using eWeb.UI.Shell;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace eWeb.Tests;

public class PermissionServiceTests : DatabaseTest
{
    private const string Origin = "https://example.com";

    private async Task<PermissionService> OpenAsync()
    {
        var service = new PermissionService(Database, NewSettings(), Time);
        await service.StartAsync();
        return service;
    }

    [Fact]
    public async Task Decisions_belong_to_one_origin_and_are_kept()
    {
        var service = await OpenAsync();
        Assert.Equal(PermissionDecision.Ask, service.Check(SitePermission.Camera, Origin, false));
        await service.SetAsync(SitePermission.Camera, Origin, PermissionDecision.Allow, isTemporary: false, isPrivate: false);
        await service.SetAsync(SitePermission.Location, Origin, PermissionDecision.Allow, isTemporary: true, isPrivate: false);
        Assert.Equal(PermissionDecision.Allow, service.Check(SitePermission.Location, Origin, false));

        service = await OpenAsync();
        Assert.Equal(PermissionDecision.Allow, service.Check(SitePermission.Camera, Origin, false));
        Assert.Equal(PermissionDecision.Ask, service.Check(SitePermission.Location, Origin, false));
        Assert.All(new[] { "http://example.com", "https://example.com:8443", "https://www.example.com", "https://example.com.evil.net" },
            other => Assert.Equal(PermissionDecision.Ask, service.Check(SitePermission.Camera, other, false)));
        Assert.Equal(PermissionDecision.Ask, service.Check(SitePermission.Microphone, Origin, false));

        await service.ResetSiteAsync(Origin);
        Assert.Empty((await OpenAsync()).Entries);
    }

    [Fact]
    public async Task Private_decisions_are_never_stored()
    {
        var service = await OpenAsync();
        await service.SetAsync(SitePermission.Camera, Origin, PermissionDecision.Allow, isTemporary: false, isPrivate: true);
        Assert.Equal(PermissionDecision.Allow, service.Check(SitePermission.Camera, Origin, isPrivate: true));
        Assert.Equal(PermissionDecision.Ask, service.Check(SitePermission.Camera, Origin, isPrivate: false));
        Assert.Empty(service.Entries);
        service.ForgetPrivate();
        Assert.Equal(PermissionDecision.Ask, service.Check(SitePermission.Camera, Origin, isPrivate: true));
        Assert.Empty((await OpenAsync()).Entries);
    }

    [Fact]
    public async Task General_decisions_apply_where_a_site_has_none()
    {
        var service = await OpenAsync();
        await service.SetDefaultAsync(SitePermission.Notifications, PermissionDecision.Block);
        await service.SetAsync(SitePermission.Notifications, Origin, PermissionDecision.Allow, false, false);
        service = await OpenAsync();
        Assert.Equal(PermissionDecision.Block, service.Check(SitePermission.Notifications, "https://other.com", false));
        Assert.Equal(PermissionDecision.Allow, service.Check(SitePermission.Notifications, Origin, false));
        Assert.Single(service.Entries);
        Assert.Equal(Enum.GetValues<SitePermission>().Order(), PermissionInfo.All.Select(p => p.Kind).Order());
    }

    [Fact]
    public async Task Unused_permissions_are_taken_back_but_blocked_sites_stay_blocked()
    {
        var service = await OpenAsync();
        foreach (var origin in new[] { "https://used.com", "https://unused.com" }) await service.SetAsync(SitePermission.Camera, origin, PermissionDecision.Allow, false, false);
        await service.SetAsync(SitePermission.Camera, "https://blocked.com", PermissionDecision.Block, false, false);
        Time.Now += TimeSpan.FromDays(60);
        service.RecordUse(SitePermission.Camera, "https://used.com");
        await Database.WriteAsync(_ => { }); // Waits for the queued write.
        Time.Now += TimeSpan.FromDays(60);
        Assert.Equal(["https://blocked.com", "https://used.com"], (await OpenAsync()).Entries.Select(e => e.Origin));
    }
}

public class SiteDataKeeperTests : ShellTest
{
    private readonly ManualTime _clock = new();

    private static SiteCookie Cookie(string domain, string name = "id") => new(name, "v", domain, "/", null, true, true, "Lax");

    private async Task<(SiteDataKeeper, SettingsService)> OpenAsync()
    {
        var settings = NewSettings();
        var keeper = new SiteDataKeeper(Engine, Shield, new CookieRuleStore(Database), settings, _clock, NullLogger<SiteDataKeeper>.Instance);
        await keeper.StartAsync();
        return (keeper, settings);
    }

    [Fact]
    public async Task Nothing_is_deleted_unless_asked()
    {
        var (keeper, _) = await OpenAsync();
        Engine.Data.Cookies.Add(Cookie("a.com"));
        await keeper.CleanAsync();
        Assert.Single(Engine.Data.Cookies);
        Assert.Equal(BrowsingData.None, Engine.Data.ClearedKinds);
    }

    [Fact]
    public async Task Rules_decide_per_site_what_survives_closing()
    {
        var (keeper, settings) = await OpenAsync();
        settings.Set(BrowserSettings.CookieRule, CookieRule.UntilExit);
        settings.Set(BrowserSettings.ClearCacheOnExit, true);
        await keeper.SetRuleAsync("kept.co.uk", CookieRule.Keep);
        await settings.FlushAsync();
        (keeper, _) = await OpenAsync();
        Assert.Equal(new SiteCookieRule("kept.co.uk", CookieRule.Keep), Assert.Single(keeper.Rules));

        Engine.Data.Cookies.AddRange([Cookie(".kept.co.uk"), Cookie("login.kept.co.uk"), Cookie(".gone.com"), Cookie("www.gone.com")]);
        await keeper.CleanAsync();
        Assert.Equal([".kept.co.uk", "login.kept.co.uk"], Engine.Data.Cookies.Select(c => c.Domain));
        Assert.Contains("https://www.gone.com", Engine.Data.Cleared);
        Assert.DoesNotContain(Engine.Data.Cleared, o => o.Contains("kept"));
        Assert.Equal(BrowsingData.Cache, Engine.Data.ClearedKinds);
    }

    [Fact]
    public async Task Data_goes_shortly_after_the_last_tab_of_its_site()
    {
        var (keeper, _) = await OpenAsync();
        await keeper.SetRuleAsync("a.com", CookieRule.UntilClosed);
        Engine.Data.Cookies.AddRange([Cookie("a.com"), Cookie("b.com")]);
        var (first, second) = ((FakeView)Engine.CreateView(new("https://a.com/"), false), (FakeView)Engine.CreateView(new("https://www.a.com/"), false));
        Engine.ChangePages();
        first.Dispose();
        Engine.ChangePages();
        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(2, Engine.Data.Cookies.Count);

        // Signing in through another site and coming back must not sign the user out.
        second.Navigate(new("https://login.net/"));
        Engine.ChangePages();
        _clock.Advance(TimeSpan.FromSeconds(5));
        second.Navigate(new("https://a.com/"));
        Engine.ChangePages();
        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(2, Engine.Data.Cookies.Count);

        second.Dispose();
        Engine.ChangePages();
        for (var i = 0; i < 200 && Engine.Data.Cookies.Count == 2; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(20));
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Assert.Equal("b.com", Assert.Single(Engine.Data.Cookies).Domain);
        Assert.Contains("https://www.a.com", Engine.Data.Cleared);
    }
}

public class PromptAndFillTests : ShellTest
{
    private const string Origin = "https://example.com";

    private static FormField Field(FieldKind kind, params FieldKind[] form) => new(Origin, kind, form.Length > 0 ? form : [kind], 10, 20, 100, 30, 1);
    private static Credential Saved(string user, string password = "pw", bool signsIn = false, string origin = Origin) => new(Guid.NewGuid(), origin, user, password, "", DateTimeOffset.UnixEpoch, SignsIn: signsIn);

    private static async Task ChooseAsync(TabPrompt prompt, string label) => await prompt.ChooseCommand.ExecuteAsync(prompt.Actions.Single(a => a.Label == label));

    [Fact]
    public async Task A_permission_question_names_the_site_that_asks_and_remembers_the_answer()
    {
        var view = OpenPage(Origin);
        List<bool> answers = [];
        view.Ask(new PermissionRequest(SitePermission.Camera, "https://frame.net", "", answers.Add));
        var prompt = Assert.Single(Window.ActiveTab.Prompts.Items);
        Assert.Equal("frame.net wants to use your camera", prompt.Title);
        Assert.Contains("embedded in example.com", prompt.Text);
        await ChooseAsync(prompt, "Always");
        Assert.Equal([true], answers);
        Assert.Empty(Window.ActiveTab.Prompts.Items);
        Assert.Equal(PermissionDecision.Allow, Context.Permissions.Check(SitePermission.Camera, "https://frame.net", false));
        Assert.Equal(PermissionDecision.Ask, Context.Permissions.Check(SitePermission.Camera, Origin, false));
    }

    [Fact]
    public async Task Other_answers_are_not_remembered_and_leaving_the_page_means_no()
    {
        var view = OpenPage(Origin);
        List<bool> answers = [];
        view.Ask(new PermissionRequest(SitePermission.Camera, Origin, "", answers.Add));
        await ChooseAsync(Window.ActiveTab.Prompts.Items[0], "Allow this time");
        view.Ask(new PermissionRequest(SitePermission.Camera, Origin, "", answers.Add));
        Window.ActiveTab.Prompts.Items[0].DismissCommand.Execute(null);
        var request = new PermissionRequest(SitePermission.Camera, Origin, "", answers.Add);
        view.Ask(request);
        request.Answer(false); // What the engine does when the page goes away.
        Assert.Empty(Window.ActiveTab.Prompts.Items);
        view.Ask(new PermissionRequest(SitePermission.Camera, Origin, "", answers.Add));
        Window.ActiveTab.Open(new("eweb://settings"));
        Assert.Equal([true, false, false, false], answers);
        Assert.Empty(Context.Permissions.Entries);
    }

    [Fact]
    public void Opening_other_programs_is_asked_every_time()
    {
        OpenPage(Origin).Ask(new PermissionRequest(SitePermission.ExternalPrograms, Origin, "Mail (mailto:)", _ => { }));
        Assert.DoesNotContain(Window.ActiveTab.Prompts.Items[0].Actions, a => a.Label is "Always" or "Until eWeb closes");
    }

    [Fact]
    public async Task A_sign_in_is_offered_for_saving_and_updating()
    {
        var view = OpenPage(Origin);
        var prompts = Window.ActiveTab.Prompts.Items;
        view.Submit(new SubmittedLogin(Origin, "anna", "one"));
        Assert.Contains("Save the password for example.com?", Assert.Single(prompts).Title);
        Assert.Empty(Context.Vault.Credentials);
        prompts[0].Input = "anna@example.com";
        await ChooseAsync(prompts[0], "Save");
        Assert.Equal(("anna@example.com", "one"), (Context.Vault.Credentials[0].UserName, Context.Vault.Credentials[0].Password));

        view.Submit(new SubmittedLogin(Origin, "anna@example.com", "one"));
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Empty(prompts);
        view.Submit(new SubmittedLogin(Origin, "ANNA@example.com", "two"));
        await ChooseAsync(Assert.Single(prompts), "Update");
        Assert.Equal("two", Assert.Single(Context.Vault.Credentials).Password);

        view.Submit(new SubmittedLogin(Origin, "other", "three"));
        await ChooseAsync(Assert.Single(prompts), "Never for this site");
        view.Submit(new SubmittedLogin(Origin, "other", "three"));
        Assert.Empty(prompts);
    }

    [Fact]
    public async Task Private_windows_fill_but_never_save()
    {
        await Context.Vault.SaveAsync(Saved("anna"));
        var window = NewWindow(isPrivate: true);
        var view = OpenPage(Origin, window);
        view.Submit(new SubmittedLogin(Origin, "bob", "secret"));
        Assert.Empty(window.ActiveTab.Prompts.Items);
        view.TurnTo(Field(FieldKind.UserName, FieldKind.UserName, FieldKind.Password));
        await window.Fill.ChooseAsync(Assert.Single(window.Fill.Suggestions));
        Assert.Equal("anna", Assert.Single(view.Filled).Values[FieldKind.UserName]);
        Assert.Null(Context.Vault.Credentials[0].LastUsed);
    }

    [Fact]
    public async Task Accounts_are_suggested_only_on_their_own_site_and_filled_after_a_choice()
    {
        await Context.Vault.SaveAsync(Saved("anna"), Saved("eve", origin: "https://example.com.evil.net"), Saved("old", origin: "http://example.com"));
        var view = OpenPage(Origin);
        view.TurnTo(Field(FieldKind.Password, FieldKind.UserName, FieldKind.Password));
        Assert.True(Window.Fill.IsOpen);
        Assert.Equal("anna", Assert.Single(Window.Fill.Suggestions).Title);
        Assert.Empty(view.Filled);
        await Window.Fill.ChooseAsync(Window.Fill.Suggestions[0]);
        Assert.Equal("pw", Assert.Single(view.Filled).Values[FieldKind.Password]);
        Assert.False(view.Filled[0].Submits);
        Assert.False(Window.Fill.IsOpen);

        view.TurnTo(Field(FieldKind.Password));
        view.TurnTo(null);
        Assert.False(Window.Fill.IsOpen);
        Context.Settings.Set(BrowserSettings.FillPasswords, false);
        view.TurnTo(Field(FieldKind.Password));
        Assert.False(Window.Fill.IsOpen);
    }

    [Fact]
    public async Task New_accounts_get_a_generated_password()
    {
        var view = OpenPage(Origin);
        view.TurnTo(Field(FieldKind.NewPassword, FieldKind.Email, FieldKind.NewPassword));
        var suggestion = Assert.Single(Window.Fill.Suggestions);
        await Window.Fill.ChooseAsync(suggestion);
        Assert.Equal(suggestion.Detail, Assert.Single(view.Filled).Values[FieldKind.NewPassword]);
        Assert.Equal(20, suggestion.Detail.Length);
    }

    [Fact]
    public async Task Addresses_can_be_switched_off_for_a_site_and_cards_need_proof_each_time()
    {
        await Context.Vault.SaveAsync(new Identity(Guid.NewGuid(), "Home") { FirstName = "Anna", City = "Gdynia" }, new PaymentCard(Guid.NewGuid(), "Visa", "Anna", "4111111111111111", 3, 2031));
        var view = OpenPage(Origin);
        view.TurnTo(Field(FieldKind.City));
        Assert.Equal(("Gdynia", "Home"), (Window.Fill.Suggestions[0].Title, Window.Fill.Suggestions[0].Detail));
        await Context.Permissions.SetAsync(SitePermission.Autofill, Origin, PermissionDecision.Block, false, false);
        view.TurnTo(Field(FieldKind.City));
        Assert.Empty(Window.Fill.Suggestions);
        await Context.Permissions.SetAsync(SitePermission.Autofill, Origin, null, false, false);

        view.TurnTo(Field(FieldKind.CardNumber));
        Assert.Contains("1111", Assert.Single(Window.Fill.Suggestions).Title);
        Verifier.Answer = UserVerification.Refused;
        await Window.Fill.ChooseAsync(Window.Fill.Suggestions[0]);
        Assert.Empty(view.Filled);
        Verifier.Answer = UserVerification.Confirmed;
        for (var i = 0; i < 2; i++)
        {
            view.TurnTo(Field(FieldKind.CardNumber));
            await Window.Fill.ChooseAsync(Window.Fill.Suggestions[0]);
        }
        Assert.Equal(3, Verifier.Count);
        Assert.Equal("03/31", view.Filled[1].Values[FieldKind.CardExpiry]);

        // Cards never go over a connection that others can read.
        view.TurnTo(Field(FieldKind.CardNumber) with { Origin = "http://example.com" });
        Assert.Empty(Window.Fill.Suggestions);
    }

    [Fact]
    public async Task A_locked_vault_offers_to_unlock()
    {
        await Context.Vault.SaveAsync(Saved("anna"));
        await Context.Vault.SetMasterPasswordAsync("master password");
        Context.Vault.Lock();
        var view = OpenPage(Origin);
        view.TurnTo(Field(FieldKind.Password));
        Assert.Equal("Unlock eWeb Vault", Assert.Single(Window.Fill.Suggestions).Title);
        Dialogs.Secrets.Enqueue("wrong");
        await Window.Fill.ChooseAsync(Window.Fill.Suggestions[0]);
        Assert.True(Context.Vault.IsLocked);
        view.TurnTo(Field(FieldKind.Password));
        Dialogs.Secrets.Enqueue("master password");
        await Window.Fill.ChooseAsync(Window.Fill.Suggestions[0]);
        Assert.False(Context.Vault.IsLocked);
        view.TurnTo(Field(FieldKind.Password));
        Assert.Equal("anna", Assert.Single(Window.Fill.Suggestions).Title);
    }

    [Fact]
    public async Task Automatic_filling_and_signing_in_need_two_separate_choices()
    {
        await Context.Vault.SaveAsync(Saved("anna", signsIn: true));
        var view = OpenPage(Origin);
        view.ShowForm(Field(FieldKind.None));
        Assert.Empty(view.Filled);
        Context.Settings.Set(BrowserSettings.SignInAutomatically, true);
        view.ShowForm(Field(FieldKind.None));
        Assert.True(Assert.Single(view.Filled).Submits);
        // A refused password must not be sent again and again.
        view.ShowForm(Field(FieldKind.None));
        Assert.Single(view.Filled);
        Context.Settings.Set(BrowserSettings.FillOnLoad, true);
        view.ShowForm(Field(FieldKind.None));
        Assert.False(view.Filled[1].Submits);
    }

    [Fact]
    public async Task Proof_of_identity_lasts_a_minute_and_is_refused_without_any_means()
    {
        var identification = Context.Identification;
        Assert.True(await identification.ConfirmAsync("show a password"));
        Assert.True(await identification.ConfirmAsync("show a password"));
        Assert.Equal(1, Verifier.Count);
        Assert.True(await identification.ConfirmAsync("export passwords", isFresh: true));
        Time.Now += TimeSpan.FromMinutes(2);
        Verifier.Answer = UserVerification.Unavailable;
        Assert.False(await identification.ConfirmAsync("show a password"));
        Assert.Single(Dialogs.Informed);
        await Context.Vault.SetMasterPasswordAsync("master password");
        Dialogs.Secrets.Enqueue("master password");
        Assert.True(await identification.ConfirmAsync("show a password"));
        Assert.Equal(3, Verifier.Count);
    }

    [Fact]
    public async Task The_site_menu_changes_the_site_in_front()
    {
        OpenPage("https://www.example.com/");
        await Context.Permissions.SetAsync(SitePermission.Camera, "https://www.example.com", PermissionDecision.Allow, false, false);
        Window.Site.Refresh();
        Assert.Contains(Window.Site.Rows, r => r.Info.Kind == SitePermission.Camera && r.Value is PermissionDecision.Allow);
        Window.Site.Rows.Single(r => r.Info.Kind == SitePermission.Sound).Value = PermissionDecision.Block;
        Assert.Equal(PermissionDecision.Block, Context.Permissions.Check(SitePermission.Sound, "https://www.example.com", false));
        Window.Site.CookieRule = CookieRule.UntilExit;
        Assert.Equal(new SiteCookieRule("example.com", CookieRule.UntilExit), Assert.Single(Context.SiteData.Rules));
        Window.Site.CookieRule = "Default";
        Assert.Empty(Context.SiteData.Rules);
        Window.ActiveTab.Open(new("eweb://settings"));
        Window.Site.Refresh();
        Assert.False(Window.Site.IsWebPage);
    }
}

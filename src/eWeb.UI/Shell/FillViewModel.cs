using CommunityToolkit.Mvvm.ComponentModel;
using eWeb.Core;
using eWeb.Vault;

namespace eWeb.UI.Shell;

/// <summary>One thing that can be done with the field the user turned to.</summary>
public sealed record FillSuggestion(string Glyph, string Title, string Detail, Func<Task> Run)
{
    // Read aloud by screen readers.
    public override string ToString() => Detail.Length > 0 ? $"{Title}, {Detail}" : Title;
}

/// <summary>Offers saved accounts, addresses and cards for the active page. Nothing is filled before the user picks it.</summary>
public sealed partial class FillViewModel(BrowserWindowViewModel window) : ObservableObject
{
    private const int MaxShown = 8;

    private TabViewModel? _tab;

    [ObservableProperty] public partial IReadOnlyList<FillSuggestion> Suggestions { get; private set; } = [];
    [ObservableProperty] public partial bool IsOpen { get; private set; }

    /// <summary>Where the suggestions belong. In units of the page, before zoom.</summary>
    public FormField? Field { get; private set; }

    /// <summary>The keyboard is in the list, so the page reports that its field was left.</summary>
    public bool HasKeyboard { get; set; }

    private ProfileContext Context => window.Context;

    public void OnTabChanged(TabViewModel? tab)
    {
        if (_tab is not null) _tab.FieldChanged -= OnFieldChanged;
        _tab = tab;
        if (tab is not null) tab.FieldChanged += OnFieldChanged;
        Close();
    }

    public void Close()
    {
        IsOpen = HasKeyboard = false;
        Field = null;
        Suggestions = [];
    }

    public async Task ChooseAsync(FillSuggestion suggestion)
    {
        IsOpen = HasKeyboard = false;
        window.FocusPage();
        await suggestion.Run();
        Close();
    }

    private void OnFieldChanged(object? sender, FormField? field)
    {
        if (field is null && HasKeyboard) return;
        Close();
        if (field is null) return;
        Field = field;
        Show();
    }

    private void Show()
    {
        Suggestions = Field is { } field ? [.. Build(field)] : [];
        IsOpen = Suggestions.Count > 0;
    }

    private IEnumerable<FillSuggestion> Build(FormField field)
    {
        var settings = Context.Settings;
        // An e-mail field next to a password is where most sites ask for the account.
        var isLogin = field.IsLogin || (field.Kind == FieldKind.Email && (field.Form.Contains(FieldKind.Password) || field.IsSignUp));
        if (isLogin && settings.Get(BrowserSettings.FillPasswords)) return BuildLogins(field);
        if (field.IsLogin || Context.Permissions.Check(SitePermission.Autofill, field.Origin, window.IsPrivate) == PermissionDecision.Block) return [];
        if (field.IsCard) return settings.Get(BrowserSettings.FillCards) && IsProtected(field.Origin) ? BuildCards(field) : [];
        return settings.Get(BrowserSettings.FillIdentities) ? BuildIdentities(field) : [];
    }

    private IEnumerable<FillSuggestion> BuildLogins(FormField field)
    {
        var vault = Context.Vault;
        if (vault.IsLocked)
        {
            yield return new("\uE72E", "Unlock eWeb Vault", "to see your accounts", Unlock(field));
            yield break;
        }
        foreach (var credential in vault.Credentials.Where(c => c.Origin == field.Origin).OrderByDescending(c => c.LastUsed).Take(MaxShown))
            yield return new("\uE77B", credential.UserName.Length > 0 ? credential.UserName : "No user name", SiteOrigin.Display(credential.Origin), () => FillLoginAsync(field, credential, false));
        if (field.IsSignUp && field.Kind == FieldKind.NewPassword && !window.IsPrivate)
        {
            var password = PasswordTools.Generate(PasswordRecipe.From(Context.Settings));
            yield return new("\uE8D7", "Use a strong password", password, () => FillAsync(field, new Dictionary<FieldKind, string> { [FieldKind.NewPassword] = password }));
        }
        else if (field.IsSignUp && BuildIdentities(field).ToList() is { Count: > 0 } identities && !vault.Credentials.Any(c => c.Origin == field.Origin))
            foreach (var identity in identities) yield return identity;
    }

    private IEnumerable<FillSuggestion> BuildIdentities(FormField field)
    {
        var vault = Context.Vault;
        // A locked vault stays silent here. Every contact form would ask for the master password otherwise.
        foreach (var identity in vault.Identities.Take(MaxShown))
        {
            var values = FormValues.Of(identity);
            if (values.GetValueOrDefault(field.Kind == FieldKind.UserName ? FieldKind.Email : field.Kind) is { Length: > 0 } preview)
                yield return new("\uE779", preview, identity.Label, () => FillAsync(field, values));
        }
    }

    private IEnumerable<FillSuggestion> BuildCards(FormField field)
    {
        var vault = Context.Vault;
        if (vault.IsLocked)
        {
            yield return new("\uE72E", "Unlock eWeb Vault", "to see your cards", Unlock(field));
            yield break;
        }
        foreach (var card in vault.Cards.Take(MaxShown))
            yield return new("\uE8C7", $"{card.Label} •••• {card.LastDigits}", $"{card.Month:00}/{card.Year % 100:00}", async () =>
            {
                if (await Context.Identification.ConfirmAsync("fill in a payment card", isFresh: true)) await FillAsync(field, FormValues.Of(card));
            });
    }

    private Func<Task> Unlock(FormField field) => () =>
    {
        if (!Context.Identification.Unlock()) return Task.CompletedTask;
        // Shown again after ChooseAsync has cleaned up.
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(() => { Field = field; Show(); });
        return Task.CompletedTask;
    };

    /// <summary>Fills an account without a question, where the user asked for that in the settings.</summary>
    public static async Task FillOnLoadAsync(TabViewModel tab, FormField field)
    {
        var (context, settings) = (tab.Context, tab.Context.Settings);
        if (!settings.Get(BrowserSettings.FillPasswords) || context.Vault.IsLocked || tab.View is not { } view) return;
        var known = context.Vault.Credentials.Where(c => c.Origin == field.Origin).ToList();
        var signsIn = settings.Get(BrowserSettings.SignInAutomatically) && known.Count(c => c.SignsIn) == 1 ? known.Single(c => c.SignsIn) : null;
        // Once only, or a wrong password would be sent again and again until the site locks the account.
        if (signsIn is not null && !context.SignedIn.Add($"{field.Origin} {signsIn.Id} {tab.IsPrivate}")) signsIn = null;
        var chosen = signsIn ?? (settings.Get(BrowserSettings.FillOnLoad) && known.Count == 1 ? known[0] : null);
        if (chosen is not null) await view.FillAsync(field, FormValues.Of(chosen), submits: signsIn is not null);
    }

    private async Task FillLoginAsync(FormField field, Credential credential, bool submits)
    {
        if (await FillAsync(field, FormValues.Of(credential), submits) && !window.IsPrivate) await Context.Vault.SaveAsync(credential with { LastUsed = DateTimeOffset.UtcNow });
    }

    private Task FillAsync(FormField field, IReadOnlyDictionary<FieldKind, string> values) => FillAsync(field, values, false);

    private async Task<bool> FillAsync(FormField field, IReadOnlyDictionary<FieldKind, string> values, bool submits)
    {
        if (_tab?.View is not { } view) return false;
        var isFilled = await view.FillAsync(field, values, submits);
        if (!isFilled && _tab is { } tab) tab.Notice = "eWeb could not fill this form. The page may have changed, or it would send the data without encryption.";
        return isFilled;
    }

    private static bool IsProtected(string origin) => origin.StartsWith("https://", StringComparison.Ordinal) || new Uri(origin).IsLoopback;
}

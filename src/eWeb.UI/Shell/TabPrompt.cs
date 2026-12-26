using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;

namespace eWeb.UI.Shell;

public sealed record PromptAction(string Label, Func<Task> Run, bool IsPrimary = false);

/// <summary>A question shown above a page until it is answered.</summary>
public sealed partial class TabPrompt(string glyph, string title, string text, IReadOnlyList<PromptAction> actions, Action<TabPrompt> close, Action? dismissed = null) : ObservableObject
{
    private bool _isClosed;

    public string Glyph { get; } = glyph;
    public string Title { get; } = title;
    public string Text { get; } = text;
    public IReadOnlyList<PromptAction> Actions { get; } = actions;

    /// <summary>The label of an editable value, or empty when there is nothing to edit.</summary>
    public string InputLabel { get; init; } = "";
    [ObservableProperty] public partial string Input { get; set; } = "";

    [RelayCommand]
    private async Task Choose(PromptAction action)
    {
        Close();
        await action.Run();
    }

    [RelayCommand]
    private void Dismiss()
    {
        Close();
        dismissed?.Invoke();
    }

    public void Close()
    {
        if (_isClosed) return;
        _isClosed = true;
        close(this);
    }
}

/// <summary>The questions of one tab: what its page may do, and whether to keep a password.</summary>
public sealed class TabPrompts
{
    private readonly TabViewModel _tab;
    private readonly ObservableCollection<TabPrompt> _items = [];
    private TabPrompt? _login;

    public TabPrompts(TabViewModel tab)
    {
        _tab = tab;
        Items = new(_items);
    }

    public ReadOnlyObservableCollection<TabPrompt> Items { get; }

    public void Add(PermissionRequest request)
    {
        var permissions = _tab.Context.Permissions;
        var info = PermissionInfo.Of(request.Kind);
        var isOwn = SiteOrigin.Of(_tab.Address) == request.Origin;
        Func<Task> Answer(PermissionDecision? decision, bool isTemporary, bool isAllowed) => async () =>
        {
            // Answered first, so the page is not kept waiting for the disk.
            request.Answer(isAllowed);
            if (decision is not null) await permissions.SetAsync(request.Kind, request.Origin, decision, isTemporary, _tab.IsPrivate);
        };

        List<PromptAction> actions =
        [
            new("Allow this time", Answer(null, false, true), IsPrimary: true),
            new("In this tab", () =>
            {
                _tab.AllowHere(request.Origin, request.Kind);
                request.Answer(true);
                return Task.CompletedTask;
            }),
        ];
        if (info.CanAlwaysAllow && _tab.IsPrivate) actions.Add(new("Allow in private windows", Answer(PermissionDecision.Allow, true, true)));
        else if (info.CanAlwaysAllow)
        {
            actions.Add(new("Until eWeb closes", Answer(PermissionDecision.Allow, true, true)));
            actions.Add(new("Always", Answer(PermissionDecision.Allow, false, true)));
        }
        actions.Add(new("Block", Answer(PermissionDecision.Block, _tab.IsPrivate, false)));

        var text = string.Join(" ", new[]
        {
            isOwn ? "" : $"This site is embedded in {HostOf(_tab.Address)}.", request.Detail,
        }.Where(t => t.Length > 0));
        var prompt = new TabPrompt(info.Glyph, $"{SiteOrigin.Display(request.Origin)} wants to {info.Request}", text, actions, p => _items.Remove(p), () => request.Answer(false));
        // The page moved on, so nobody needs an answer any more.
        request.Answered += (_, _) => prompt.Close();
        _items.Add(prompt);
    }

    public async Task OfferToSaveAsync(SubmittedLogin login)
    {
        var context = _tab.Context;
        var vault = context.Vault;
        if (_tab.IsPrivate || vault.Problem.Length > 0 || vault.ExcludedOrigins.Contains(login.Origin)) return;

        _login?.Close();
        var known = vault.Credentials.Where(c => c.Origin == login.Origin).ToList();
        var same = login.UserName.Length > 0
            ? known.FirstOrDefault(c => c.UserName.Equals(login.UserName, StringComparison.OrdinalIgnoreCase))
            : known.FirstOrDefault(c => c.Password == login.Password);
        if (same is not null && same.Password == login.Password)
        {
            await vault.SaveAsync(same with { LastUsed = DateTimeOffset.UtcNow });
            return;
        }

        var site = SiteOrigin.Display(login.Origin);
        TabPrompt? prompt = null;
        prompt = _login = new TabPrompt("\uE8D7", same is null ? $"Save the password for {site}?" : $"Update the password for {site}?",
            vault.IsLocked ? "eWeb Vault is locked and will ask for your master password." : "It is stored encrypted on this PC only.",
            [
                new(same is null ? "Save" : "Update", () => SaveAsync(login, prompt!.Input.Trim()), IsPrimary: true),
                new("Not now", () => Task.CompletedTask),
                new("Never for this site", () => vault.SetExcludedAsync(login.Origin, true)),
            ], p => { _items.Remove(p); if (_login == p) _login = null; })
        { InputLabel = "User name", Input = same?.UserName ?? login.UserName };
        _items.Add(prompt);
    }

    public void Clear()
    {
        foreach (var prompt in _items.ToArray()) prompt.DismissCommand.Execute(null);
    }

    private async Task SaveAsync(SubmittedLogin login, string userName)
    {
        var vault = _tab.Context.Vault;
        if (!_tab.Context.Identification.Unlock()) return;
        // Looked up again, because the vault may have been locked when the question was asked.
        var known = vault.Credentials.FirstOrDefault(c => c.Origin == login.Origin && c.UserName.Equals(userName, StringComparison.OrdinalIgnoreCase));
        var now = DateTimeOffset.UtcNow;
        await vault.SaveAsync(known is null
            ? new Credential(Guid.NewGuid(), login.Origin, userName, login.Password, "", now, now)
            : known with { Password = login.Password, ChangedAt = now, LastUsed = now });
    }

    private static string HostOf(Uri address) => SiteOrigin.Of(address) is { } origin ? SiteOrigin.Display(origin) : "this page";
}

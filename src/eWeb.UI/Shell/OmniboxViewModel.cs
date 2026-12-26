using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using eWeb.Core;
using eWeb.Security;

namespace eWeb.UI.Shell;

/// <param name="Run">Receives the window and whether to open in a new tab.</param>
/// <param name="Fill">Text placed in the address bar while the suggestion is selected.</param>
public sealed record Suggestion(string Glyph, string Title, string Detail, Action<BrowserWindowViewModel, bool> Run, string? Fill = null)
{
    public override string ToString() => Detail.Length == 0 ? Title : $"{Title}, {Detail}";
}

/// <summary>An address split so the part that identifies the site can stand out.</summary>
public sealed record AddressDisplay(string Prefix, string Host, string Suffix, bool IsSuspicious)
{
    public static AddressDisplay Empty { get; } = new("", "", "", false);

    public static AddressDisplay From(Uri address, bool showFull)
    {
        if (address == TabViewModel.NewTabAddress || address.AbsoluteUri == "about:blank") return Empty;
        if (address.Scheme is not ("http" or "https")) return new(address.Scheme + "://", address.Host, address.PathAndQuery.TrimEnd('/'), false);

        var inspection = HostInspector.Inspect(address);
        var host = inspection.DisplayHost;
        var prefix = showFull ? address.Scheme + "://" : "";
        if (!showFull && host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) && host.Count(c => c == '.') > 1) host = host[4..];
        var suffix = (address.IsDefaultPort ? "" : $":{address.Port}") + Uri.UnescapeDataString(address.PathAndQuery) + address.Fragment;
        // Hidden control and direction characters could make an address read differently from where it leads.
        suffix = string.Concat(suffix.Select(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format ? '�' : c));
        return new(prefix, host, !showFull && suffix == "/" ? "" : suffix, inspection.IsSuspicious);
    }
}

/// <summary>The address bar: understands addresses, searches, calculations and @ commands.</summary>
public sealed partial class OmniboxViewModel(BrowserWindowViewModel window) : ObservableObject
{
    private const int MaxSuggestions = 9;
    private static readonly TimeSpan RemoteDelay = TimeSpan.FromMilliseconds(45);

    private CancellationTokenSource? _pending;

    /// <summary>The editable text. While not editing it follows the page.</summary>
    [ObservableProperty] public partial string Text { get; set; } = "";

    [ObservableProperty] public partial bool IsEditing { get; private set; }
    [ObservableProperty] public partial AddressDisplay Display { get; private set; } = AddressDisplay.Empty;
    [ObservableProperty] public partial IReadOnlyList<Suggestion> Suggestions { get; private set; } = [];

    public void BeginEditing()
    {
        IsEditing = true;
    }

    /// <summary>Discards what was typed and shows the page's address again.</summary>
    public void ShowAddress()
    {
        Cancel();
        IsEditing = false;
        OnAddressChanged();
    }

    public void OnAddressChanged()
    {
        if (window.ActiveTab is not { } tab) return;
        Display = AddressDisplay.From(tab.Address, window.Context.Settings.Get(BrowserSettings.ShowFullAddress));
        if (!IsEditing) Text = tab.Address == TabViewModel.NewTabAddress ? "" : tab.Address.AbsoluteUri;
    }

    public void Cancel()
    {
        _pending?.Cancel();
        _pending = null;
        Suggestions = [];
    }

    /// <summary>Opens what was typed, or the chosen suggestion.</summary>
    public void Submit(Suggestion? suggestion, bool inNewTab)
    {
        var text = Text;
        Cancel();
        if (suggestion is not null) suggestion.Run(window, inNewTab);
        else if (text.TrimStart().StartsWith('@') && FindScope(text) is { } scope) { scope.Open(window); }
        else if (AddressParser.Resolve(text, window.Context.SearchEngines.All, window.Context.SearchEngines.Default) is { } address) Open(window, address, inNewTab);
        else return;
        ShowAddress();
        window.FocusPage();
    }

    /// <summary>Text on the clipboard that "Paste and go" would open.</summary>
    public void PasteAndGo()
    {
        if (!Clipboard.ContainsText()) return;
        Text = Clipboard.GetText().ReplaceLineEndings(" ").Trim();
        Submit(null, inNewTab: false);
    }

    public async Task SuggestAsync(string text)
    {
        Cancel();
        if (string.IsNullOrWhiteSpace(text)) return;
        var cancellation = _pending = new CancellationTokenSource();
        try
        {
            var local = await GetLocalAsync(text.TrimStart());
            if (cancellation.IsCancellationRequested) return;
            Suggestions = local;
            if (!CanAskRemotely(text)) return;

            await Task.Delay(RemoteDelay, cancellation.Token);
            var engine = window.Context.SearchEngines.Default;
            var remote = await window.Context.Suggestions.GetAsync(engine, text.Trim(), cancellation.Token);
            if (cancellation.IsCancellationRequested) return;
            var known = local.Select(s => s.Title).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
            Suggestions = [.. local.Concat(remote.Where(known.Add).Select(query =>
                new Suggestion("\uE721", query, engine.Name, (w, t) => Open(w, engine.Search(query), t), query))).Take(MaxSuggestions)];
        }
        catch (OperationCanceledException) { } // Superseded by newer text.
    }

    /// <summary>Completes a typed beginning to a visited host, such as "git" to "github.com".</summary>
    public string? Complete(string typed)
    {
        if (typed.Length == 0 || typed.Any(char.IsWhiteSpace) || typed.StartsWith('@')) return null;
        foreach (var fill in Suggestions.Select(s => s.Fill).OfType<string>())
        {
            var visible = Strip(fill);
            if (visible.StartsWith(typed, StringComparison.OrdinalIgnoreCase) && visible.Length > typed.Length && AddressParser.Parse(visible) is not null) return typed + visible[typed.Length..];
        }
        return null;

        static string Strip(string address)
        {
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)) return address;
            return uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
        }
    }

    // Nothing typed here may leave the PC unless the user turned this on, and an address or command is never a search.
    private bool CanAskRemotely(string text) =>
        !window.IsPrivate && window.Context.Settings.Get(BrowserSettings.RemoteSuggestions)
        && !text.TrimStart().StartsWith('@') && AddressParser.Parse(text) is null && !text.Contains("://");

    private async Task<IReadOnlyList<Suggestion>> GetLocalAsync(string text)
    {
        if (text.StartsWith('@')) return await GetScopedAsync(text);

        var results = new List<Suggestion>();
        var context = window.Context;
        if (Calculator.TryEvaluate(text) is { } result)
            results.Add(new("\uE8EF", $"= {result}", "Copy the result", (_, _) => Clipboard.SetText(result)));

        if (AddressParser.TryMatchKeyword(text, context.SearchEngines.All) is (var engine, var query))
            results.Add(new("\uE721", query, $"Search with {engine.Name}", (w, t) => Open(w, engine.Search(query), t)));
        else if (AddressParser.Parse(text) is { } address)
            results.Add(new("\uE774", text, "Open this address", (w, t) => Open(w, address, t)));
        else
        {
            var search = text.Trim();
            results.Add(new("\uE721", search, $"Search with {context.SearchEngines.Default.Name}", (w, t) => Open(w, w.Context.SearchEngines.Default.Search(search), t)));
        }

        if (context.Settings.Get(BrowserSettings.SwitchToOpenTab)) results.AddRange(FindTabs(text).Where(s => s.Title.Length > 0).Take(3));
        if (context.Settings.Get(BrowserSettings.BookmarkSuggestions)) results.AddRange(FindBookmarks(text).Take(4));
        if (context.Settings.Get(BrowserSettings.HistorySuggestions))
        {
            // A bookmarked page is usually in the history as well.
            var known = results.Select(r => r.Fill).OfType<string>().ToHashSet();
            results.AddRange((await FindHistoryAsync(text, 6)).Where(s => !known.Contains(s.Fill!)));
        }
        return [.. results.Take(MaxSuggestions)];
    }

    private async Task<IReadOnlyList<Suggestion>> GetScopedAsync(string text)
    {
        var space = text.IndexOf(' ');
        if (space < 0 || FindScope(text) is not { } scope)
            return [.. Scopes.Where(s => s.Name.StartsWith(text.Split(' ')[0], StringComparison.OrdinalIgnoreCase))
                .Select(s => new Suggestion(s.Glyph, s.Name, s.Description, (w, _) => s.Open(w), s.Name + " "))];
        return [.. (await scope.Search(this, text[space..].Trim())).Take(MaxSuggestions)];
    }

    internal IEnumerable<Suggestion> FindTabs(string text) => window.Shell.Windows
        .Where(w => w.Context == window.Context && w.IsPrivate == window.IsPrivate)
        .SelectMany(w => w.AllTabs.Select(tab => (w, tab)))
        .Where(p => p.tab != window.ActiveTab && (p.tab.Title.Contains(text, StringComparison.CurrentCultureIgnoreCase) || p.tab.Address.AbsoluteUri.Contains(text, StringComparison.OrdinalIgnoreCase)))
        .Select(p => new Suggestion("\uE8A9", p.tab.Title, "Switch to this tab", (_, _) =>
        {
            p.w.Activate(p.tab);
            p.w.Shell.Activate(p.w);
        }));

    internal async Task<IEnumerable<Suggestion>> FindHistoryAsync(string text, int limit) =>
        (await window.Context.History.SuggestAsync(text, limit)).Select(entry =>
        {
            var address = new Uri(entry.Address);
            return new Suggestion("\uE81C", entry.Title.Length > 0 ? entry.Title : entry.Host, AddressDisplay.From(address, false) is var d ? d.Host + d.Suffix : "",
                (w, t) => Open(w, address, t), entry.Address);
        });

    internal IEnumerable<Suggestion> FindBookmarks(string text) => window.Context.Bookmarks.Search(text).Where(b => !b.IsFolder).OrderByDescending(b => b.IsFavorite).Select(b =>
    {
        var address = new Uri(b.Address);
        return new Suggestion("\uE734", b.Title, AddressDisplay.From(address, false) is var d ? d.Host + d.Suffix : "", (w, t) => Open(w, address, t), b.Address);
    });

    private IEnumerable<Suggestion> FindDownloads(string text) => window.Downloads.List.Rows.Where(r => r.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase))
        .Select(r => new Suggestion("\uE896", r.Name, r.Detail, (w, _) => w.OpenInternal("downloads")));

    private IEnumerable<Suggestion> FindWorkspaces(string text) => window.IsPrivate ? [] : window.Context.Workspaces.All.Where(w => w.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase))
        .Select(w => new Suggestion(w.Glyph, w.Name, w.Id == window.Workspace.Id ? "Open in this window" : "Switch to this workspace", (target, _) => target.OpenWorkspace(w.Id)));

    private IEnumerable<Suggestion> FindAddons(string text) => window.Addons.Items.Where(i => i.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
        .Select(i => new Suggestion("\uEA86", i.Name, i.Addon.IsEnabled ? "" : "Off", (w, _) => w.Addons.Open(i)));

    private static void Open(BrowserWindowViewModel window, Uri address, bool inNewTab)
    {
        if (inNewTab) window.NewTab(address);
        else window.ActiveTab.Open(address);
    }

    private static Scope? FindScope(string text) => Scopes.FirstOrDefault(s => s.Name.Equals(text.TrimStart().Split(' ')[0], StringComparison.OrdinalIgnoreCase));

    private static readonly IReadOnlyList<Scope> Scopes =
    [
        new("@tabs", "\uE8A9", "Search open tabs", w => w.SearchTabs(), (o, text) => Task.FromResult(o.FindTabs(text))),
        new("@history", "\uE81C", "Search visited pages", w => w.OpenInternal("history"), (o, text) => o.FindHistoryAsync(text, MaxSuggestions)),
        new("@bookmarks", "\uE734", "Search bookmarks. #tag finds tags", w => w.OpenInternal("bookmarks"), (o, text) => Task.FromResult(o.FindBookmarks(text))),
        new("@downloads", "\uE896", "Find a download", w => w.OpenInternal("downloads"), (o, text) => Task.FromResult(o.FindDownloads(text))),
        new("@settings", "\uE713", "Find a setting", w => w.OpenInternal("settings"), (_, text) => Task.FromResult(SettingsSearch.Find(text)
            .Select(s => new Suggestion("\uE713", s.Title, s.Category, (w, _) => w.OpenSettings(s))))),
        new("@workspace", "\uE821", "Switch to another workspace", w => w.OpenInternal("workspaces"), (o, text) => Task.FromResult(o.FindWorkspaces(text))),
        new("@extensions", "\uEA86", "Find an installed add-on", w => w.OpenInternal("extensions"), (o, text) => Task.FromResult(o.FindAddons(text))),
    ];

    private sealed record Scope(string Name, string Glyph, string Description, Action<BrowserWindowViewModel> Open, Func<OmniboxViewModel, string, Task<IEnumerable<Suggestion>>> Search);
}

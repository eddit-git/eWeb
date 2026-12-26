using eWeb.Core;

namespace eWeb.UI.Shell;

/// <summary>Everything that belongs to one running profile. Two profiles never share an instance of any of these.</summary>
public sealed class ProfileContext
{
    public required Profile Profile { get; init; }
    public required IBrowserEngine Engine { get; init; }
    public required ISettingsService Settings
    {
        get;
        init
        {
            field = value;
            _startValues = [.. BrowserSettings.All.Where(s => s.RequiresRestart).Select(s => (s, value.GetValue(s)))];
        }
    }

    private readonly IReadOnlyList<(SettingDefinition Setting, object Value)> _startValues = [];

    /// <summary>Whether the engine still works with other values than the settings have now.</summary>
    public bool NeedsRestart => Settings.Get(BrowserSettings.LogNextStart) || _startValues.Any(s => !Settings.GetValue(s.Setting).Equals(s.Value));
    public required IHistoryService History { get; init; }
    public required ISessionManager Sessions { get; init; }
    public required IPrivacyShield Shield { get; init; }
    public required ISearchEngineStore SearchEngines { get; init; }
    public required ISuggestionClient Suggestions { get; init; }
    public required IDiagnosticsService Diagnostics { get; init; }
    public required IVault Vault { get; init; }
    public required Identification Identification { get; init; }
    public required IBreachClient Breaches { get; init; }
    public required IPermissionService Permissions { get; init; }
    public required ISiteDataKeeper SiteData { get; init; }
    public required IAddonService Addons { get; init; }
    public required IDownloadService Downloads { get; init; }
    public required IBookmarkService Bookmarks { get; init; }
    public required IReadingList ReadingList { get; init; }
    public required IIconStore Icons { get; init; }
    public required ILinkChecker Links { get; init; }
    public required IWorkspaceStore Workspaces { get; init; }
    public required ITabRuleStore TabRules { get; init; }
    public required IWeatherClient Weather { get; init; }
    public required ITranslationClient Translations { get; init; }
    public required INoteStore Notes { get; init; }
    public required ISiteLookStore SiteLooks { get; init; }
    public ResourceMonitor Resources => field ??= new ResourceMonitor(Engine);
    public required IConnectionTester Connections { get; init; }
    public required ProfilePaths Folder { get; init; }
    public required eWeb.Backup.IBackupService Backups { get; init; }
    public required eWeb.Backup.IBrowserImport Import { get; init; }

    /// <summary>New versions of eWeb, which are the same for all profiles.</summary>
    public IUpdateService? Updates { get; init; }

    /// <summary>This run is without experiments, add-ons and graphics card.</summary>
    public bool IsSafeMode { get; init; }
    public KeyMap Keys => field ??= new KeyMap(Settings);
    public RecentlyClosed RecentlyClosed { get; } = new();

    /// <summary>Accounts that were signed in automatically during this run.</summary>
    public HashSet<string> SignedIn { get; } = [];
}

/// <summary>Tabs and windows that can be reopened during this run, newest last.</summary>
public sealed class RecentlyClosed
{
    private const int Limit = 50;
    private readonly List<ClosedItem> _items = [];

    public IReadOnlyList<ClosedItem> Items => _items;

    public void Add(ClosedItem item)
    {
        _items.Add(item);
        if (_items.Count > Limit) _items.RemoveAt(0);
    }

    public void Clear() => _items.Clear();

    public ClosedItem? Take(ClosedItem? item = null)
    {
        item ??= _items.LastOrDefault();
        return item is not null && _items.Remove(item) ? item : null;
    }
}

/// <summary>Holds a single tab at its old position, or a whole window when <paramref name="Window"/> is set.</summary>
public sealed record ClosedItem(TabState Tab, int Index, SavedWindow? Window = null);

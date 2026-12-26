using eWeb.UI.Pages;

namespace eWeb.UI.Shell;

/// <param name="Create">Builds the page's view model. A view model that is disposable is disposed when the tab leaves the page.</param>
public sealed record InternalPage(string Name, string Title, string Glyph, Func<TabViewModel, object> Create);

/// <summary>
/// The eweb:// pages. They are native controls rather than web pages, so no website can ever reach them,
/// imitate their origin or call into them.
/// </summary>
public static class InternalPages
{
    public const string Scheme = "eweb";

    public static IReadOnlyList<InternalPage> All { get; } =
    [
        new("newtab", "New Tab", "\uE8A5", tab => new NewTabViewModel(tab)),
        new("settings", "Settings", "\uE713", tab => new SettingsViewModel(tab)),
        new("privacy", "Privacy", "\uEA18", tab => new PrivacyViewModel(tab)),
        new("shield", "eWeb Shield", "\uEA18", tab => new ShieldViewModel(tab)),
        new("passwords", "eWeb Vault", "\uE8D7", tab => new VaultViewModel(tab)),
        new("cookies", "Cookies and site data", "\uE8F1", tab => new SiteDataViewModel(tab, isStorage: false)),
        new("storage", "Website storage", "\uEDA2", tab => new SiteDataViewModel(tab, isStorage: true)),
        new("permissions", "Website permissions", "\uE72E", tab => new PermissionsViewModel(tab)),
        new("tabs", "Tabs", "\uE8A9", tab => new TabsViewModel(tab)),
        new("workspaces", "Workspaces", "\uE821", tab => new WorkspacesViewModel(tab)),
        new("themes", "Themes", "\uE790", tab => new ThemesViewModel(tab)),
        new("layout", "Layout", "\uE8A1", tab => new LayoutViewModel(tab)),
        new("looks", "Look of websites", "\uE771", tab => new LooksViewModel(tab)),
        new("shortcuts", "Keyboard and mouse", "\uE92E", tab => new ShortcutsViewModel(tab)),
        new("extensions", "Add-ons", "\uEA86", tab => new AddonsViewModel(tab)),
        new("history", "History", "\uE81C", tab => new HistoryViewModel(tab)),
        new("bookmarks", "Bookmarks", "\uE734", tab => new BookmarksViewModel(tab)),
        new("downloads", "Downloads", "\uE896", tab => new DownloadsViewModel(tab)),
        new("reading", "Reading list", "\uE736", tab => new ReadingListViewModel(tab)),
        new("reader", "Reader", "\uE736", tab => new ReaderViewModel(tab)),
        new("cleardata", "Clear browsing data", "\uE74D", tab => new ClearDataViewModel(tab)),
        new("performance", "Performance", "\uE9D9", tab => new PerformanceViewModel(tab)),
        new("source", "Page source", "\uE943", tab => new SourceViewModel(tab)),
        new("backup", "Backups", "\uE8F7", tab => new BackupViewModel(tab)),
        new("import", "Import", "\uE8B5", tab => new ImportViewModel(tab)),
        new("flags", "Experiments", "\uE9CA", tab => new ExperimentsViewModel(tab)),
        new("network", "Network", "\uE968", tab => new NetworkViewModel(tab)),
        new("about", "About eWeb", "\uE946", tab => new AboutViewModel(tab)),
    ];

    private static readonly InternalPage Unknown = new("", "Page not found", "\uE783", tab => new UnknownPageViewModel(tab.Address));

    public static bool IsInternal(Uri address) => address.Scheme == Scheme;

    public static InternalPage Find(Uri address) =>
        All.FirstOrDefault(p => p.Name.Equals(address.Host, StringComparison.OrdinalIgnoreCase)) ?? Unknown;

    public static Uri Address(string name) => new($"{Scheme}://{name}");
}

using System.Reflection;

namespace eWeb.Core;

public enum StartupMode { RestoreSession, NewTab, HomePage }
public enum MotionLevel { System, Full, Reduced, Off }
public enum NewTabPosition { End, AfterCurrent }
public enum CloseTabFocus { LastUsed, Neighbour }
public enum NewTabBackground { Particles, Plain, Gradient, Picture }
public enum GraphicsBackend { Automatic, Direct3D11, OpenGL, Vulkan }
public enum ProxyMode { System, None, Custom, Script }
public enum SecureDnsMode { Automatic, Off, Prefer, Only }
public enum HttpsMode { Off, Prefer, Only }
public enum MemorySaverMode { Off, Shrink, Unload }
public enum EnergySaverMode { Never, OnBattery, Always }
public enum DownloadQuestion { None, Confirm, Place }
public enum DownloadNotice { None, List, ListAndTaskbar }
public enum BookmarkBarMode { Always, NewTabOnly, Never }
public enum PageColorScheme { Theme, Windows, Light, Dark }
public enum EdgePosition { Top, Bottom }
public enum PanelSide { Left, Right }

/// <summary>Who translates pages. Nobody until the user chooses.</summary>
public enum TranslationProvider { None, Google, Server }

public enum TabMiddleClick { Close, Nothing, Reload, Duplicate, Pin }
public enum TabWheel { Scroll, Switch }
public enum TabPosition { Top, Left, Right, Bottom }
public enum TypingSoundStyle { Off, CreamyThock, SoftMechanical, CrispClick, MinimalTap }

/// <summary>
/// Every setting eWeb has. A setting is added here only together with the code that obeys it.
/// </summary>
public static class BrowserSettings
{
    public const string General = "General", Appearance = "Appearance", Tabs = "Tabs", Startup = "Startup",
        Search = "Search Engines", AddressBar = "Address Bar", History = "History", Privacy = "Privacy", AdBlocking = "Advertisement Blocking", TrackerProtection = "Tracker Protection", Fingerprinting = "Fingerprinting Protection", Security = "Security", Cookies = "Cookies", SiteStorage = "Website Storage", Passwords = "Password Manager", Autofill = "Autofill", Permissions = "Website Permissions", Performance = "Performance", Network = "Network", Developer = "Developer Tools", Addons = "Add-ons", Accessibility = "Accessibility", Bookmarks = "Bookmarks", Downloads = "Downloads", Backup = "Backup and Import", Languages = "Translation", Input = "Keyboard and Mouse";

    public static readonly Setting<StartupMode> StartupMode = new("startup.mode", Startup, "When eWeb starts", "What to show in the first window.", Core.StartupMode.RestoreSession)
    {
        Choices = [new(Core.StartupMode.RestoreSession, "Continue where you left off"), new(Core.StartupMode.NewTab, "Open a new tab"), new(Core.StartupMode.HomePage, "Open the home page")],
        Keywords = "session restore launch open",
    };

    public static readonly Setting<string> HomePage = new("general.homePage", General, "Home page", "Opened by the home button. Leave empty to use the new tab page.", "")
    {
        IsValid = value => value.Length == 0 || AddressParser.Parse(value) is { Scheme: "http" or "https" },
        Keywords = "start website",
    };

    public static readonly Setting<bool> ConfirmCloseWindow = new("general.confirmClose", General, "Ask before closing several tabs", "Shows a question when a window with more than one tab is closed.", false) { Keywords = "quit exit warn" };

    public static readonly Setting<SettingLevel> SettingsLevel = new("general.settingsLevel", General, "Settings to show", "Advanced and Expert add options that most people never need.", SettingLevel.Basic)
    {
        Choices = [new(SettingLevel.Basic, "Basic"), new(SettingLevel.Advanced, "Advanced"), new(SettingLevel.Expert, "Expert")],
    };

    public static readonly Setting<MotionLevel> Motion = new("accessibility.motion", Accessibility, "Animations", "Controls how much the interface moves.", MotionLevel.System)
    {
        Choices = [new(MotionLevel.System, "Follow Windows"), new(MotionLevel.Full, "All animations"), new(MotionLevel.Reduced, "Fades only"), new(MotionLevel.Off, "None")],
        Keywords = "reduced motion transitions effects",
    };

    public static readonly Setting<ThemeSwitching> ThemeMode = new("appearance.themeMode", Appearance, "Choose the theme", "The second theme is meant for the day.", ThemeSwitching.Fixed)
    {
        Choices = [new(ThemeSwitching.Fixed, "Always the first theme"), new(ThemeSwitching.Windows, "Follow light and dark of Windows"), new(ThemeSwitching.Schedule, "By time of day")], Keywords = "dark light automatic schedule system",
    };

    /// <summary>The choices are the themes themselves, so the settings page fills them in.</summary>
    public static readonly Setting<string> Theme = new("appearance.theme", Appearance, "Theme", "Used always, or in the dark.", "midnight-glass") { Keywords = "color colour dark look skin" };
    public static readonly Setting<string> LightTheme = new("appearance.lightTheme", Appearance, "Second theme", "Used while Windows is light or during the day, if you chose that above.", "minimal-light") { Keywords = "color colour light look skin" };
    public static readonly Setting<int> DayStart = new("appearance.dayStart", Appearance, "The day starts at", "The hour when the second theme takes over.", 7) { Maximum = 23, Level = SettingLevel.Advanced, Keywords = "theme schedule" };
    public static readonly Setting<int> NightStart = new("appearance.nightStart", Appearance, "The night starts at", "The hour when the first theme takes over.", 20) { Maximum = 23, Level = SettingLevel.Advanced, Keywords = "theme schedule" };
    public static readonly Setting<string> OwnThemes = new("appearance.ownThemes", Appearance, "Own themes", "Themes made or imported on the themes page.", "") { IsStructured = true, IsValid = value => ThemeFile.ReadList(value) is not null };

    public static readonly Setting<InterfaceDensity> Density = new("appearance.density", Appearance, "Size of buttons and tabs", "Compact leaves more room for pages. Touch makes everything easier to hit with a finger.", InterfaceDensity.Comfortable)
    {
        Choices = [new(InterfaceDensity.Compact, "Compact"), new(InterfaceDensity.Comfortable, "Comfortable"), new(InterfaceDensity.Touch, "Touch")], Keywords = "spacing small large finger",
    };

    public static readonly Setting<WindowMaterial> Material = new("appearance.material", Appearance, "Glass behind the window", "Lets colors from behind shine through the title bar and the toolbar. Needs Windows 11 22H2 or newer, and transparency effects turned on in Windows.", WindowMaterial.None)
    {
        Choices = [new(WindowMaterial.None, "Off"), new(WindowMaterial.Mica, "Mica: colors of the wallpaper"), new(WindowMaterial.Acrylic, "Acrylic: blurred view of what is behind")], Keywords = "mica acrylic transparent blur glass",
    };

    public static readonly Setting<PageColorScheme> PageColors = new("appearance.pageColors", Appearance, "Colors of websites", "Tells websites whether you prefer light or dark. Sites that offer only one look stay as they are.", PageColorScheme.Theme)
    {
        Choices = [new(PageColorScheme.Theme, "Match the theme of eWeb"), new(PageColorScheme.Windows, "Same as Windows"), new(PageColorScheme.Light, "Light"), new(PageColorScheme.Dark, "Dark")], Keywords = "dark mode prefers-color-scheme",
    };

    public static readonly Setting<bool> DarkenWebsites = new("appearance.darken", Appearance, "Darken light websites", "Chromium recolors sites that have no dark look of their own. Single sites can be left out in the menu beside the address.", false) { Keywords = "dark mode night force" };
    public static readonly Setting<bool> ShowStatusBar = new("appearance.statusBar", Appearance, "Show the status bar", "Shows the eWeb version and page sandbox status below the page.", false) { Level = SettingLevel.Advanced, Keywords = "chromium version sandbox" };
    public static readonly Setting<bool> ShowWorkspaces = new("appearance.workspaces", Appearance, "Show workspace button", "Shows the workspace switcher next to the tabs.", true) { Keywords = "workspace switcher hide" };

    // ---- YouTube Shield & Enhancer ----

    public static readonly Setting<bool> YouTubeAdBlock = new("youtube.adBlock", AdBlocking, "YouTube ad blocker", "Blocks YouTube video ads, mid-rolls, feed ads and anti-adblock popups.", true) { Keywords = "youtube yt ads adblock popup" };
    public static readonly Setting<bool> YouTubeHideShorts = new("youtube.hideShorts", AdBlocking, "Hide YouTube Shorts", "Hides Shorts shelves, Shorts in search results and the Shorts sidebar button.", true) { Keywords = "youtube yt shorts" };
    public static readonly Setting<bool> YouTubeHideBloat = new("youtube.hideBloat", AdBlocking, "Hide YouTube promos and bloat", "Hides Premium promos, merch shelves, banners and sponsored cards on YouTube.", true) { Keywords = "youtube yt promos merch bloat" };
    public static readonly Setting<bool> YouTubeHideEndCards = new("youtube.hideEndCards", AdBlocking, "Hide YouTube end-screen cards", "Hides video overlays and suggested cards at the end of YouTube videos.", false) { Keywords = "youtube yt endscreen cards annotations" };
    public static readonly Setting<bool> YouTubeHideComments = new("youtube.hideComments", AdBlocking, "Hide YouTube comments", "Hides the comments section below YouTube videos.", false) { Keywords = "youtube yt comments focus" };
    public static readonly Setting<bool> YouTubeAudioOnly = new("youtube.audioOnly", AdBlocking, "YouTube audio-only mode", "Plays YouTube as audio only without rendering video frames, saving GPU, CPU and bandwidth.", false) { Keywords = "youtube yt audio podcast music background" };
    public static readonly Setting<bool> YouTubeSponsorBlock = new("youtube.sponsorBlock", AdBlocking, "Skip YouTube sponsors (SponsorBlock)", "Automatically skips sponsor segments, self-promotion, intros and outros using SponsorBlock.", true) { Keywords = "youtube yt sponsorblock skip sponsor intro outro" };

    // ---- Audio Mixer & Enhancer ----

    public static readonly Setting<int> AudioGain = new("audio.gain", General, "Audio volume boost (%)", "Amplifies page audio up to 400%. 100% is normal volume.", 100) { Minimum = 0, Maximum = 400, Keywords = "audio mixer volume boost gain louder" };
    public static readonly Setting<int> AudioBass = new("audio.bass", General, "Audio bass boost (dB)", "Boosts or cuts low frequencies (120 Hz).", 0) { Minimum = -12, Maximum = 18, Keywords = "audio mixer bass eq equalizer" };
    public static readonly Setting<int> AudioTreble = new("audio.treble", General, "Audio treble (dB)", "Boosts or cuts high frequencies (4 kHz).", 0) { Minimum = -12, Maximum = 12, Keywords = "audio mixer treble eq equalizer" };
    public static readonly Setting<bool> AudioCompressor = new("audio.compressor", General, "Audio vocal & loudness compressor", "Evens out quiet voices and loud peaks for podcasts and videos.", false) { Keywords = "audio mixer compressor podcast voice" };
    public static readonly Setting<bool> AudioMono = new("audio.mono", General, "Force mono audio", "Downmixes stereo audio into mono.", false) { Keywords = "audio mixer mono stereo" };
    public static readonly Setting<string> YouTubeBarColor = new("youtube.barColor", Appearance, "YouTube progress bar color", "Custom color for the YouTube video player progress bar. Leave empty for YouTube default.", "")
    {
        Choices =
        [
            new("", "Default (YouTube Red)"),
            new("#00E5FF", "Cyan"),
            new("#A855F7", "Neon Purple"),
            new("#10B981", "Emerald"),
            new("#F59E0B", "Gold"),
            new("#EC4899", "Pink"),
            new("#FFFFFF", "White"),
        ],
        Keywords = "youtube yt player bar color enhancer",
    };
    public static readonly Setting<bool> ShowDeveloperBar = new("appearance.developerBar", Appearance, "Show facts about the page", "A thin bar below the page with the answer of the server, the number of requests, their size and the time it took to load.", false) { Level = SettingLevel.Advanced, Keywords = "developer information status requests size" };

    public static readonly Setting<EdgePosition> ToolbarPosition = new("layout.toolbarPosition", Appearance, "Position of the address bar", "The address bar and the buttons beside it.", EdgePosition.Top)
    {
        Choices = [new(EdgePosition.Top, "Top"), new(EdgePosition.Bottom, "Bottom")], Keywords = "toolbar layout move",
    };

    public static readonly Setting<PanelSide> SidePanelPosition = new("layout.sidePanel", Appearance, "Position of the side panel", "Where bookmarks, notes and the other lists appear.", PanelSide.Left)
    {
        Choices = [new(PanelSide.Left, "Left"), new(PanelSide.Right, "Right")], Keywords = "sidebar layout move",
    };

    /// <summary>Ids of commands and parts of the toolbar, in order.</summary>
    public static readonly Setting<string> Toolbar = new("layout.toolbar", Appearance, "Buttons of the toolbar", "Arranged on the layout page.", Layouts.DefaultToolbar) { IsStructured = true, IsValid = Layouts.IsToolbar };
    public static readonly Setting<string> SideSections = new("layout.sideSections", Appearance, "Lists in the side panel", "Arranged on the layout page.", Layouts.DefaultSections) { IsStructured = true, IsValid = Layouts.IsList };
    public static readonly Setting<string> WebPanels = new("layout.webPanels", Appearance, "Websites in the side panel", "Added in the side panel.", "") { IsStructured = true, IsValid = value => Core.WebPanels.Read(value) is not null };
    public static readonly Setting<string> OwnLayouts = new("layout.own", Appearance, "Own layouts", "Saved on the layout page.", "") { IsStructured = true, IsValid = value => LayoutFile.ReadList(value) is not null };

    public static readonly Setting<NewTabBackground> NewTabBackground = new("appearance.newTabBackground", Appearance, "New tab background", "The particles gather around the pointer. They stand still when animations are off.", Core.NewTabBackground.Particles)
    {
        Choices = [new(Core.NewTabBackground.Particles, "Interactive particles"), new(Core.NewTabBackground.Plain, "Colors of the theme"), new(Core.NewTabBackground.Gradient, "Own gradient"), new(Core.NewTabBackground.Picture, "Own picture")], Keywords = "start page wallpaper interactive mouse",
    };

    public static readonly Setting<bool> MinimalNewTab = new("newTab.minimal", Appearance, "Minimal new tab page", "Shows only the time and the search. Your widgets are kept.", false) { Keywords = "dashboard simple clean" };
    public static readonly Setting<int> WidgetOpacity = new("newTab.widgetOpacity", Appearance, "Opacity of widgets", "Lower values let more of the background through, in percent.", 60) { Minimum = 0, Maximum = 100, Keywords = "transparency dashboard new tab" };
    public static readonly Setting<int> NewTabBlur = new("newTab.blur", Appearance, "Blur of the own picture", "0 shows it sharp.", 0) { Minimum = 0, Maximum = 60, Keywords = "background new tab" };
    public static readonly Setting<string> NewTabPicture = new("newTab.picture", Appearance, "Own picture", "Chosen on the new tab page.", "") { IsStructured = true };
    public static readonly Setting<string> GradientStart = new("newTab.gradientStart", Appearance, "First color of the gradient", "Chosen on the new tab page.", "#101C3D") { IsStructured = true, IsValid = Core.Theme.IsColor };
    public static readonly Setting<string> GradientEnd = new("newTab.gradientEnd", Appearance, "Second color of the gradient", "Chosen on the new tab page.", "#3B1D5E") { IsStructured = true, IsValid = Core.Theme.IsColor };
    public static readonly Setting<string> Widgets = new("newTab.widgets", Appearance, "Widgets", "Arranged on the new tab page.", "") { IsStructured = true, IsValid = value => Dashboard.Read(value) is not null };
    public static readonly Setting<string> DialTiles = new("newTab.dial", Appearance, "Speed dial", "Arranged on the new tab page.", "") { IsStructured = true, IsValid = value => SpeedDial.Read(value) is not null };
    public static readonly Setting<int> ParticleSpacing = new("appearance.particleSpacing", Appearance, "Number of particles", "Fewer particles use less power.", 32)
    {
        Choices = [new(44, "Few"), new(32, "Normal"), new(23, "Many")], Maximum = 60, Minimum = 12, Level = SettingLevel.Advanced, Keywords = "new tab background",
    };

    public static readonly Setting<TabPosition> TabPosition = new("tabs.position", Tabs, "Position of the tabs", "Tabs at the side show more of their titles and can be nested.", Core.TabPosition.Top)
    {
        Choices = [new(Core.TabPosition.Top, "Top"), new(Core.TabPosition.Left, "Left"), new(Core.TabPosition.Right, "Right"), new(Core.TabPosition.Bottom, "Bottom")], Keywords = "vertical horizontal strip tree sidebar",
    };

    public static readonly Setting<int> SideTabsWidth = new("tabs.sideWidth", Tabs, "Width of tabs at the side", "Narrow tabs show only the pictures of the sites.", 230) { Minimum = 56, Maximum = 420, Level = SettingLevel.Advanced, Keywords = "vertical compact" };

    public static readonly Setting<bool> NestTabs = new("tabs.nest", Tabs, "Nest tabs at the side", "Shows tabs below the one whose link opened them. Only when the tabs are at the left or right.", true) { Keywords = "tree hierarchy children" };
    public static readonly Setting<bool> TabPreviews = new("tabs.previews", Tabs, "Show a preview", "Shows a picture of the page and its details when the pointer rests on a tab.", true) { Keywords = "thumbnail hover card" };

    public static readonly Setting<int> SleepMinutes = new("tabs.sleep", Tabs, "Put tabs to sleep", "Stops what a page does while nobody looks at it. It goes on where it was when you return.", 30)
    {
        Choices = [new(0, "Never"), new(5, "After 5 minutes"), new(15, "After 15 minutes"), new(30, "After 30 minutes"), new(60, "After 1 hour"), new(180, "After 3 hours")], Maximum = 180, Keywords = "suspend freeze memory battery performance",
    };

    public static readonly Setting<int> UnloadHours = new("tabs.unload", Tabs, "Unload tabs from memory", "Frees all memory of a page. It loads again when you return, and what you typed there is lost.", 0)
    {
        Choices = [new(0, "Never"), new(1, "After 1 hour"), new(4, "After 4 hours"), new(12, "After 12 hours"), new(24, "After 1 day")], Maximum = 24, Level = SettingLevel.Advanced, Keywords = "discard memory ram performance",
    };

    public static readonly Setting<bool> KeepPinnedAwake = new("tabs.keepPinned", Tabs, "Keep pinned tabs awake", "Pinned tabs neither sleep nor get unloaded.", true) { Keywords = "suspend discard" };
    public static readonly Setting<string> AwakeSites = new("tabs.awakeSites", Tabs, "Sites that stay awake", "Separate them with commas, such as chat.example.com, example.org. Tabs that play sound or use the camera or microphone always stay awake.", "") { Keywords = "suspend discard exceptions" };

    public static readonly Setting<NewTabPosition> NewTabPosition = new("tabs.newTabPosition", Tabs, "Open new tabs", "Where a new tab appears.", Core.NewTabPosition.End)
    {
        Choices = [new(Core.NewTabPosition.End, "At the end"), new(Core.NewTabPosition.AfterCurrent, "Next to the current tab")],
    };

    public static readonly Setting<CloseTabFocus> CloseTabFocus = new("tabs.closeFocus", Tabs, "After closing a tab, go to", "Which tab is shown next.", Core.CloseTabFocus.LastUsed)
    {
        Choices = [new(Core.CloseTabFocus.LastUsed, "The last one used"), new(Core.CloseTabFocus.Neighbour, "The one beside it")],
    };

    public static readonly Setting<bool> CloseWindowWithLastTab = new("tabs.closeWindowWithLast", Tabs, "Close the window with its last tab", "Disabled: closing the last tab always opens a new tab instead of closing eWeb.", false);

    public static readonly Setting<bool> SwitchToOpenTab = new("tabs.switchToOpen", Tabs, "Offer tabs that are already open", "Suggests switching to an open tab instead of opening the same address again.", true) { Keywords = "duplicate" };

    public static readonly Setting<string> DefaultSearchEngine = new("search.default", Search, "Default search engine", "Used when the address bar text is not an address.", "duckduckgo") { Keywords = "google bing brave startpage ecosia" };

    public static readonly Setting<bool> RemoteSuggestions = new("search.remoteSuggestions", Search, "Suggestions from the search engine", "Sends what you type in the address bar to the default search engine as you type. Never used in private windows.", false) { Keywords = "privacy autocomplete" };

    public static readonly Setting<bool> HistorySuggestions = new("addressBar.history", AddressBar, "Suggest from browsing history", "Shows visited pages while you type.", true);

    public static readonly Setting<bool> ShowFullAddress = new("addressBar.fullAddress", AddressBar, "Always show the full address", "When off, https:// and www. are hidden until you click the address.", false) { Level = SettingLevel.Advanced, Keywords = "url scheme" };

    public static readonly Setting<TypingSoundStyle> TypingSound = new("addressBar.typingSound", AddressBar, "Address bar typing sound", "Plays a subtle, quiet key sound when typing in the address bar.", TypingSoundStyle.CreamyThock)
    {
        Choices =
        [
            new(TypingSoundStyle.Off, "Off"),
            new(TypingSoundStyle.CreamyThock, "Creamy Thock (soft & warm)"),
            new(TypingSoundStyle.SoftMechanical, "Soft Mechanical"),
            new(TypingSoundStyle.CrispClick, "Crisp Click"),
            new(TypingSoundStyle.MinimalTap, "Minimal Tap"),
        ],
        Keywords = "sound audio keyboard opera gx click mechanical",
    };

    public static readonly Setting<int> TypingSoundVolume = new("addressBar.typingSoundVolume", AddressBar, "Typing sound volume", "How loud the address bar typing sound is (0 to 100%).", 35)
    {
        Choices = [new(15, "15% (Very quiet)"), new(35, "35% (Subtle)"), new(55, "55% (Medium)"), new(80, "80% (Clear)"), new(100, "100%")],
        Minimum = 0, Maximum = 100, Keywords = "sound audio keyboard volume",
    };

    public static readonly Setting<bool> RecordHistory = new("history.record", History, "Remember browsing history", "Keeps a list of visited pages on this PC. Private windows are never recorded.", true) { Keywords = "privacy disable" };

    public static readonly Setting<int> HistoryDays = new("history.days", History, "Delete history after", "Older visits are removed when eWeb starts.", 90)
    {
        Choices = [new(7, "7 days"), new(30, "30 days"), new(90, "90 days"), new(365, "1 year"), new(0, "Never")],
        Maximum = 365, Keywords = "expire retention",
    };

    public static readonly Setting<BookmarkBarMode> BookmarkBar = new("bookmarks.bar", Bookmarks, "Show the bookmarks bar", "The row of bookmarks below the address bar.", BookmarkBarMode.NewTabOnly)
    {
        Choices = [new(BookmarkBarMode.Always, "Always"), new(BookmarkBarMode.NewTabOnly, "Only on the new tab page"), new(BookmarkBarMode.Never, "Never")], Keywords = "toolbar favorites favourites",
    };

    public static readonly Setting<EdgePosition> BookmarkBarPosition = new("bookmarks.barPosition", Bookmarks, "Position of the bookmarks bar", "Above or below the page.", EdgePosition.Top)
    {
        Choices = [new(EdgePosition.Top, "Top"), new(EdgePosition.Bottom, "Bottom")], Level = SettingLevel.Advanced, Keywords = "layout move",
    };

    public static readonly Setting<bool> BookmarkSuggestions = new("bookmarks.suggest", Bookmarks, "Suggest bookmarks in the address bar", "Shows matching bookmarks while you type.", true) { Keywords = "autocomplete" };
    public static readonly Setting<bool> SaveArticles = new("readingList.saveText", Bookmarks, "Save the text of pages in the reading list", "Keeps the readable text of an added page on this PC, so it can be read without a connection. Pictures are not saved.", true) { Keywords = "offline article reading list" };

    // ---- Keyboard and mouse ----

    /// <summary>Only the commands whose keys differ from the default.</summary>
    public static readonly Setting<string> Shortcuts = new("keys.own", Input, "Keyboard shortcuts", "Arranged on the page for shortcuts.", "") { IsStructured = true, IsValid = value => KeyLists.Read(value) is not null };
    public static readonly Setting<string> Gestures = new("mouse.gestureMap", Input, "Commands of mouse gestures", "Arranged on the page for shortcuts.", "") { IsStructured = true, IsValid = value => KeyLists.Read(value) is not null };
    public static readonly Setting<bool> UseGestures = new("mouse.gestures", Input, "Mouse gestures", "Hold the right button, move the mouse and let go. While this is on, websites that use the right button for dragging, such as some maps, no longer notice it.", false) { Keywords = "right button movement" };
    public static readonly Setting<bool> UseRocker = new("mouse.rocker", Input, "Go back and forward with both buttons", "Hold the right button and click the left one to go back. The other way round goes forward.", false) { Keywords = "rocker gesture" };

    public static readonly Setting<TabMiddleClick> TabMiddleClick = new("mouse.tabMiddleClick", Input, "Middle click on a tab", "What the wheel does when it is pressed on a tab.", Core.TabMiddleClick.Close)
    {
        Choices = [new(Core.TabMiddleClick.Close, "Closes it"), new(Core.TabMiddleClick.Reload, "Reloads it"), new(Core.TabMiddleClick.Duplicate, "Duplicates it"), new(Core.TabMiddleClick.Pin, "Pins or unpins it"), new(Core.TabMiddleClick.Nothing, "Does nothing")], Keywords = "wheel button",
    };

    public static readonly Setting<TabWheel> TabWheel = new("mouse.tabWheel", Input, "Turning the wheel over the tabs", "Scrolling only matters when there are more tabs than fit.", Core.TabWheel.Scroll)
    {
        Choices = [new(Core.TabWheel.Scroll, "Scrolls the tabs"), new(Core.TabWheel.Switch, "Switches to the next tab")], Keywords = "scroll",
    };

    // ---- Translation ----

    public static readonly Setting<TranslationProvider> Translator = new("translate.provider", Languages, "Translate with", "Google receives the address of the page or the selected text. Your own server receives the text of the page. Nothing is sent until you ask for a translation.", TranslationProvider.None)
    {
        Choices = [new(TranslationProvider.None, "Ask when I translate"), new(TranslationProvider.Google, "Google Translate, in a new tab"), new(TranslationProvider.Server, "Own LibreTranslate server, inside the page")], Keywords = "translation language google libretranslate",
    };

    public static readonly Setting<string> TranslationLanguage = new("translate.language", Languages, "Translate into", "The language you want to read.", Translation.OwnLanguage)
    {
        Choices = [.. Translation.Languages.Select(l => new SettingChoice(l.Code, l.Name))], Keywords = "translation language",
    };

    public static readonly Setting<string> TranslationServer = new("translate.server", Languages, "Address of the LibreTranslate server", "Such as https://translate.example.com. Without https only a server on this PC is accepted.", "") { IsValid = value => value.Length == 0 || Translation.ToServer(value) is not null, Level = SettingLevel.Advanced, Keywords = "libretranslate" };

    public static readonly Setting<int> ReaderTextSize = new("reader.textSize", Accessibility, "Text size in the reader", "Used for saved articles and for reader mode.", 18) { Minimum = 12, Maximum = 32, Step = 1, Keywords = "font article reading list" };

    public static readonly Setting<bool> CheckUpdates = new("updates.check", Security, "Look for new versions of eWeb", "Asks the update source of this eWeb at each start. Copies without one, such as the portable version, never ask. Chromium is updated by Windows either way.", true) { Keywords = "update version upgrade" };
    public static readonly Setting<UpdateChannel> UpdateChannel = new("updates.channel", Security, "Versions to use", "Beta versions arrive earlier and are tested less.", Core.UpdateChannel.Stable)
    {
        Choices = [new(Core.UpdateChannel.Stable, "Stable"), new(Core.UpdateChannel.Beta, "Beta")], Keywords = "update beta stable channel",
    };
    public static readonly Setting<BackupSchedule> BackupSchedule = new("backup.schedule", Backup, "Back up automatically", "Keeps copies of this profile on this PC. They are as readable as the profile itself, and the vault in them stays encrypted for your Windows account.", Core.BackupSchedule.Weekly)
    {
        Choices = [new(Core.BackupSchedule.Off, "Never"), new(Core.BackupSchedule.Daily, "Every day"), new(Core.BackupSchedule.Weekly, "Every week")], Keywords = "copy save restore",
    };
    public static readonly Setting<int> BackupsKept = new("backup.kept", Backup, "Automatic backups to keep", "Older ones are deleted.", 3)
    {
        Choices = [new(1, "1"), new(3, "3"), new(5, "5"), new(10, "10"), new(30, "30")], Minimum = 1, Maximum = 100,
    };
    public static readonly Setting<bool> BackupHistory = new("backup.history", Backup, "Include history in automatic backups", "Pages that you delete from the history later would still be in older backups.", false);
    public static readonly Setting<string> BackupFolder = new("backup.folder", Backup, "Keep automatic backups in", "Leave empty to use the folder of the profile. Another drive also protects you when this one fails.", "")
    {
        IsFolder = true, IsValid = value => value.Length == 0 || (Path.IsPathFullyQualified(value) && value.IndexOfAny(Path.GetInvalidPathChars()) < 0), Keywords = "location directory path",
    };

    public static readonly Setting<string> DownloadFolder = new("downloads.folder", Downloads, "Save files to", "Leave empty to use the Downloads folder of Windows.", "")
    {
        IsFolder = true, IsValid = value => value.Length == 0 || (Path.IsPathFullyQualified(value) && value.IndexOfAny(Path.GetInvalidPathChars()) < 0), Keywords = "location directory path",
    };

    public static readonly Setting<DownloadQuestion> DownloadQuestion = new("downloads.question", Downloads, "Before saving a file", "Files that can run code always need your confirmation.", Core.DownloadQuestion.None)
    {
        Choices = [new(Core.DownloadQuestion.None, "Save it right away"), new(Core.DownloadQuestion.Confirm, "Ask whether to keep it"), new(Core.DownloadQuestion.Place, "Ask where to save it")], Keywords = "prompt confirm location",
    };

    public static readonly Setting<bool> SortDownloads = new("downloads.sort", Downloads, "Sort files into folders by type", "Creates folders such as Pictures, Documents and Archives inside the download folder.", false) { Keywords = "organize organise category" };

    public static readonly Setting<int> ParallelDownloads = new("downloads.parallel", Downloads, "Files to download at the same time", "Others wait in the queue.", 4)
    {
        Choices = [new(1, "1"), new(2, "2"), new(4, "4"), new(8, "8"), new(0, "No limit")], Maximum = 8, Level = SettingLevel.Advanced, Keywords = "queue concurrent limit",
    };

    public static readonly Setting<DownloadNotice> DownloadNotice = new("downloads.notice", Downloads, "When a download starts or ends", "The button in the toolbar always shows the progress.", Core.DownloadNotice.List)
    {
        Choices = [new(Core.DownloadNotice.None, "Do nothing else"), new(Core.DownloadNotice.List, "Show the list for a moment"), new(Core.DownloadNotice.ListAndTaskbar, "Also flash the taskbar button at the end")], Keywords = "notification popup alert",
    };

    public static readonly Setting<int> DownloadDays = new("downloads.days", Downloads, "Remove downloads from the list after", "Checked when eWeb starts. The files stay where they are.", 90)
    {
        Choices = [new(1, "1 day"), new(7, "7 days"), new(30, "30 days"), new(90, "90 days"), new(0, "Never")], Maximum = 365, Keywords = "history expire retention",
    };

    // ---- eWeb Shield ----

    public static readonly Setting<ProtectionLevel> ShieldLevel = new("shield.level", Privacy, "Protection level", "Used on every site that has no level of its own.", ProtectionLevel.Balanced)
    {
        Choices =
        [
            new(ProtectionLevel.Disabled, "Disabled"), new(ProtectionLevel.Standard, "Standard: blocks ads and trackers"),
            new(ProtectionLevel.Balanced, "Balanced: also limits tracker storage and asks sites not to sell your data"),
            new(ProtectionLevel.Strict, "Strict: also hides where you came from. May break some sites"),
            new(ProtectionLevel.Custom, "Custom: uses the switches in the next categories"),
        ],
        Keywords = "shield adblock advertisement tracker privacy block",
    };

    public static readonly Setting<bool> ShieldStatistics = new("shield.statistics", Privacy, "Keep Shield statistics", "Remembers on this PC which sites tried to load what. Private windows are never recorded.", true) { Keywords = "dashboard counter events" };

    public static readonly Setting<int> ShieldDays = new("shield.days", Privacy, "Delete Shield statistics after", "Older entries are removed when eWeb starts.", 90)
    {
        Choices = [new(1, "1 day"), new(7, "7 days"), new(30, "30 days"), new(90, "90 days"), new(365, "1 year")], Maximum = 365, Keywords = "retention expire",
    };

    public static readonly Setting<bool> CustomBlocking = new("shield.custom.requests", AdBlocking, "Block requests", "Stops ads and trackers before they load. Used by the Custom level.", true) { Level = SettingLevel.Advanced };
    public static readonly Setting<bool> CustomHiding = new("shield.custom.elements", AdBlocking, "Hide page elements", "Hides empty ad spaces and sponsored boxes. Used by the Custom level.", true) { Level = SettingLevel.Advanced, Keywords = "cosmetic" };
    public static readonly Setting<bool> UpdateFilters = new("shield.updateLists", AdBlocking, "Update filter lists automatically", "Downloads new versions from each list's own server when the list says it is outdated.", true) { Keywords = "easylist subscription" };

    public static readonly Setting<bool> CustomParameters = new("shield.custom.parameters", TrackerProtection, "Remove tracking parameters", "Opens links without additions such as utm_source and fbclid. Used by the Custom level.", true) { Level = SettingLevel.Advanced, Keywords = "gclid utm link" };
    public static readonly Setting<bool> CustomReferrer = new("shield.custom.referrer", TrackerProtection, "Hide the page you came from", "Sends no Referer header to other sites. Can break sign-in, payments and embedded videos. Used by the Custom level.", false) { Level = SettingLevel.Advanced, Keywords = "referer referrer" };
    public static readonly Setting<bool> CustomOptOut = new("shield.custom.optOut", TrackerProtection, "Ask sites not to sell or share your data", "Sends the Global Privacy Control header. Sites decide whether to respect it. Used by the Custom level.", true) { Level = SettingLevel.Advanced, Keywords = "gpc do not track" };

    public static readonly Setting<TrackerStorageLevel> CustomTrackerStorage = new("shield.custom.storage", TrackerProtection, "Limit storage for known trackers", "Uses the tracking prevention built into the engine, including its limits on third-party cookies. Applies to the whole profile. Used by the Custom level.", TrackerStorageLevel.Balanced)
    {
        Choices = [new(TrackerStorageLevel.Off, "Off"), new(TrackerStorageLevel.Basic, "Basic"), new(TrackerStorageLevel.Balanced, "Balanced"), new(TrackerStorageLevel.Strict, "Strict")],
        Level = SettingLevel.Advanced, Keywords = "third-party cookies",
    };

    public static readonly Setting<string> ExtraParameters = new("shield.extraParameters", TrackerProtection, "More parameters to remove", "Names separated by spaces. End a name with * to cover everything that starts with it.", "")
    {
        IsValid = value => value.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(name => name != "*" && name.TrimEnd('*').All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.')),
        Level = SettingLevel.Expert, Keywords = "utm tracking",
    };

    public static readonly Setting<LocalAddressPolicy> LocalAddresses = new("fingerprint.webrtc", Fingerprinting, "Addresses revealed by video calls (WebRTC)", "Limits which of your network addresses a page can find out.", LocalAddressPolicy.Default)
    {
        Choices = [new(LocalAddressPolicy.Default, "Engine default"), new(LocalAddressPolicy.PublicOnly, "Only the public address"), new(LocalAddressPolicy.ProxyOnly, "Only through a proxy. Breaks most calls without one")],
        RequiresRestart = true, Keywords = "ip leak local",
    };

    public static readonly Setting<bool> HideHardware = new("fingerprint.hardware", Fingerprinting, "Report common hardware (experimental)", "Says 4 processor cores and 8 GB of memory, whatever this PC has. Sites may use fewer threads. Background scripts (workers) can still see the memory size.", false) { Level = SettingLevel.Advanced, Keywords = "cpu cores memory" };
    public static readonly Setting<bool> HideGraphicsCard = new("fingerprint.graphics", Fingerprinting, "Hide the graphics card name (experimental)", "Gives a general name to pages that ask WebGL for the exact model. Other graphics details stay readable, and a page can notice the change.", false) { Level = SettingLevel.Advanced, Keywords = "webgl gpu" };
    public static readonly Setting<bool> AlterCanvas = new("fingerprint.canvas", Fingerprinting, "Disguise drawings read back by pages (experimental)", "Changes a few pixels in a way that stays the same on one site until eWeb restarts. Can affect online image editors. Background scripts (workers) are not covered.", false) { Level = SettingLevel.Advanced, Keywords = "canvas" };

    public static readonly Setting<bool> SmartScreen = new("security.smartScreen", Security, "Check sites with Microsoft Defender SmartScreen", "Warns about known phishing and malware sites. Sends addresses to Microsoft to check them.", true) { Keywords = "phishing malware safe browsing" };

    // ---- Cookies, storage and permissions ----

    public static readonly Setting<bool> BlockThirdPartyCookies = new("cookies.blockThirdParty", Cookies, "Block third-party cookies", "Stops sites embedded in a page from using their cookies there. Some sign-in windows and embedded videos need them.", false) { RequiresRestart = true, Keywords = "tracking cross-site" };

    public static readonly Setting<CookieRule> CookieRule = new("cookies.rule", Cookies, "Keep cookies and site data", "Used for every site that has no rule of its own. Deleting them signs you out.", Core.CookieRule.Keep)
    {
        Choices = [new(Core.CookieRule.Keep, "Until they expire"), new(Core.CookieRule.UntilExit, "Until eWeb closes"), new(Core.CookieRule.UntilClosed, "Until the last tab of the site closes")],
        Keywords = "session delete exit cleanup retention",
    };

    public static readonly Setting<bool> ClearCacheOnExit = new("storage.clearCache", SiteStorage, "Empty the cache when eWeb closes", "Deletes stored copies of pages and pictures. Sites load more slowly on the next visit.", false) { Keywords = "cleanup exit temporary files" };

    public static readonly Setting<int> PermissionDays = new("permissions.days", Permissions, "Take back unused permissions after", "Sites you allowed something have to ask again when they have not used it for this long. Checked when eWeb starts.", 90)
    {
        Choices = [new(30, "30 days"), new(90, "90 days"), new(180, "180 days"), new(365, "1 year"), new(0, "Never")], Maximum = 365, Keywords = "expire revoke",
    };

    // ---- eWeb Vault ----

    public static readonly Setting<bool> SavePasswords = new("vault.offerToSave", Passwords, "Offer to save passwords", "Asks after you sign in to a site. Never asks in private windows.", true) { Keywords = "remember credentials vault" };
    public static readonly Setting<bool> FillPasswords = new("vault.suggest", Passwords, "Suggest saved accounts", "Shows your accounts when you click a sign-in field. Nothing is filled until you choose one.", true) { Keywords = "autofill login vault" };
    public static readonly Setting<bool> FillOnLoad = new("vault.fillOnLoad", Passwords, "Fill sign-in forms when a page opens", "Fills the account without a click if the site has exactly one saved. Any script running on that site can then read it.", false) { Level = SettingLevel.Advanced, Keywords = "automatic autofill" };
    public static readonly Setting<bool> SignInAutomatically = new("vault.signIn", Passwords, "Sign in automatically", "Also sends the form, once per site and run of eWeb, for accounts where you turned this on.", false) { Level = SettingLevel.Advanced, Keywords = "auto login" };

    public static readonly Setting<int> VaultLockMinutes = new("vault.lockMinutes", Passwords, "Lock the vault after", "Time without use before the master password is needed again. The vault also locks with Windows. Has no effect without a master password.", 15)
    {
        Choices = [new(1, "1 minute"), new(5, "5 minutes"), new(15, "15 minutes"), new(60, "1 hour"), new(0, "Only when eWeb closes or Windows locks")], Maximum = 60, Keywords = "auto-lock timeout",
    };

    public static readonly Setting<int> ClipboardSeconds = new("vault.clipboardSeconds", Passwords, "Remove copied passwords after", "Empties the clipboard if it still holds the password. Copied passwords are also kept out of clipboard history.", 30)
    {
        Choices = [new(10, "10 seconds"), new(30, "30 seconds"), new(60, "1 minute"), new(300, "5 minutes"), new(0, "Never")], Maximum = 300, Keywords = "copy clear",
    };

    public static readonly Setting<bool> BreachChecks = new("vault.breachChecks", Passwords, "Allow checks for leaked passwords", "Adds a button to the password page. It sends the first 5 characters of each password's SHA-1 hash to haveibeenpwned.com, never the password or the site.", false) { Keywords = "breach pwned security" };

    public static readonly Setting<int> GeneratedLength = new("vault.generator.length", Passwords, "Length of generated passwords", "Number of characters.", 20) { Minimum = 8, Maximum = 64, Keywords = "generator" };
    public static readonly Setting<bool> GeneratedDigits = new("vault.generator.digits", Passwords, "Use digits in generated passwords", "Adds at least one digit.", true) { Level = SettingLevel.Advanced, Keywords = "generator numbers" };
    public static readonly Setting<bool> GeneratedSymbols = new("vault.generator.symbols", Passwords, "Use symbols in generated passwords", "Adds at least one symbol.", true) { Level = SettingLevel.Advanced, Keywords = "generator special characters" };
    public static readonly Setting<bool> GeneratedReadable = new("vault.generator.readable", Passwords, "Avoid characters that look alike", "Leaves out characters such as O and 0, or l and 1, in generated passwords.", true) { Level = SettingLevel.Advanced, Keywords = "generator" };

    public static readonly Setting<bool> FillIdentities = new("autofill.identities", Autofill, "Suggest names and addresses", "Shows your saved addresses when you click a matching field. Nothing is filled until you choose one.", true) { Keywords = "form email phone" };
    public static readonly Setting<bool> FillCards = new("autofill.cards", Autofill, "Suggest payment cards", "Shows saved cards on secure pages. You confirm that it is you before a card is filled. Security codes are never stored.", true) { Keywords = "credit debit payment" };

    // ---- Engine ----

    public static readonly Setting<bool> HardwareAcceleration = new("performance.gpu", Performance, "Use hardware acceleration", "Draws pages and eWeb itself with the graphics card. Turn it off if you see flickering, black areas or driver crashes.", true) { RequiresRestart = true, Keywords = "gpu graphics card software rendering" };
    public static readonly Setting<bool> VideoAcceleration = new("performance.video", Performance, "Decode video on the graphics card", "Saves power during playback. Turn it off if videos stay black or stutter.", true) { RequiresRestart = true, Level = SettingLevel.Advanced, Keywords = "gpu media playback" };

    public static readonly Setting<GraphicsBackend> GraphicsBackend = new("performance.backend", Performance, "Graphics interface", "What Chromium uses to talk to the graphics card. Pages fall back to slower drawing if the driver does not support the choice.", Core.GraphicsBackend.Automatic)
    {
        Choices = [new(Core.GraphicsBackend.Automatic, "Automatic"), new(Core.GraphicsBackend.Direct3D11, "Direct3D 11"), new(Core.GraphicsBackend.OpenGL, "OpenGL"), new(Core.GraphicsBackend.Vulkan, "Vulkan")],
        RequiresRestart = true, Level = SettingLevel.Expert, Keywords = "angle gpu directx",
    };

    public static readonly Setting<MemorySaverMode> MemorySaver = new("performance.memorySaver", Performance, "Memory saver", "Pages in the background give memory back and take a moment longer to appear. Unloading frees all of it, but what you typed on the page is lost.", MemorySaverMode.Shrink)
    {
        Choices = [new(MemorySaverMode.Off, "Off"), new(MemorySaverMode.Shrink, "Shrink pages in the background"), new(MemorySaverMode.Unload, "Also unload tabs when memory runs short")], Keywords = "ram discard suspend",
    };
    public static readonly Setting<bool> LowMemoryMode = new("performance.lowMemory", Performance, "Low-memory mode", "Disables Chromium's back-forward page cache, prerendering and unused subsystems, optimizes JavaScript for smaller memory, puts idle tabs to sleep faster and trims unused memory.", true) { RequiresRestart = true, Keywords = "ram memory optimize bfcache v8" };
    public static readonly Setting<int> MemoryLimit = new("performance.memoryLimit", Performance, "Memory runs short at", "How much of the memory of this PC is used, by all programs together, before the memory saver unloads tabs.", 85)
    {
        Choices = [new(70, "70 %"), new(80, "80 %"), new(85, "85 %"), new(90, "90 %"), new(95, "95 %")], Minimum = 50, Maximum = 99, Level = SettingLevel.Advanced, Keywords = "ram discard",
    };
    public static readonly Setting<EnergySaverMode> EnergySaver = new("performance.energySaver", Performance, "Energy saver", "Nothing in the interface moves, and tabs fall asleep after 5 minutes.", EnergySaverMode.OnBattery)
    {
        Choices = [new(EnergySaverMode.Never, "Never"), new(EnergySaverMode.OnBattery, "While the PC runs on battery"), new(EnergySaverMode.Always, "Always")], Keywords = "battery power laptop",
    };
    public static readonly Setting<bool> SmoothScrolling = new("performance.smoothScrolling", Performance, "Smooth scrolling", "Glides instead of jumping when you turn the mouse wheel.", true) { RequiresRestart = true, Keywords = "wheel" };
    public static readonly Setting<bool> LimitBackgroundPages = new("performance.limitBackground", Performance, "Slow down pages in the background", "Saves power and processor time. Turn it off if something has to keep running at full speed in a hidden tab.", true) { RequiresRestart = true, Level = SettingLevel.Advanced, Keywords = "timer throttling hidden tabs" };

    public static readonly Setting<int> PageProcesses = new("performance.processes", Performance, "Limit page processes", "Fewer processes use less memory. Chromium still starts more when keeping sites apart requires it.", 0)
    {
        Choices = [new(0, "Automatic"), new(2, "About 2"), new(4, "About 4"), new(8, "About 8"), new(16, "About 16")], Maximum = 16, RequiresRestart = true, Level = SettingLevel.Expert, Keywords = "memory ram renderer",
    };

    public static readonly Setting<int> CacheMegabytes = new("performance.cacheSize", Performance, "Size of the cache on disk", "Stored copies of pages and pictures. Chromium removes the oldest when the limit is reached.", 0)
    {
        Choices = [new(0, "Automatic"), new(100, "100 MB"), new(500, "500 MB"), new(1000, "1 GB"), new(2000, "2 GB")], Maximum = 2000, RequiresRestart = true, Level = SettingLevel.Advanced, Keywords = "disk space",
    };

    public static readonly Setting<bool> ScriptCompiler = new("performance.jit", Performance, "Compile scripts to machine code", "Turning it off removes a common target of attacks, but scripts run much slower and WebAssembly, used by some games and editors, stops working.", true) { RequiresRestart = true, Level = SettingLevel.Expert, Keywords = "jit jitless v8 javascript security" };

    public static readonly Setting<ProxyMode> ProxyMode = new("network.proxy", Network, "Proxy", "The server through which pages are loaded.", Core.ProxyMode.System)
    {
        Choices = [new(Core.ProxyMode.System, "Same as Windows"), new(Core.ProxyMode.None, "No proxy"), new(Core.ProxyMode.Custom, "Use the address below"), new(Core.ProxyMode.Script, "Use a configuration script (PAC)")], RequiresRestart = true, Level = SettingLevel.Advanced, Keywords = "vpn socks",
    };

    public static readonly Setting<string> ProxyAddress = new("network.proxyAddress", Network, "Proxy address", "For example socks5://127.0.0.1:1080 or http://proxy.example.com:8080. eWeb asks if the proxy needs a name and password, and forgets them when it closes. Proxies of the SOCKS kind cannot use one.", "")
    {
        IsValid = value => value.Length == 0 || (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri is { Scheme: "http" or "https" or "socks4" or "socks5", UserInfo: "", AbsolutePath: "/" or "", Query: "", Fragment: "" } && uri.Host.Length > 0 && uri.Port > 0),
        RequiresRestart = true, Level = SettingLevel.Advanced, Keywords = "socks",
    };

    public static readonly Setting<string> ProxyBypass = new("network.proxyBypass", Network, "Addresses without the proxy", "Separate them with commas, such as *.example.com, 192.168.0.0/16. Enter <local> for names without a dot.", "") { IsValid = Core.ProxyBypass.IsValid, RequiresRestart = true, Level = SettingLevel.Advanced, Keywords = "exceptions direct" };
    public static readonly Setting<string> ProxyScript = new("network.proxyScript", Network, "Address of the configuration script", "Such as https://example.com/proxy.pac. The script decides which proxy each site uses.", "")
    {
        IsValid = value => value.Length == 0 || (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri is { Scheme: "http" or "https", UserInfo: "" } && uri.Host.Length > 0), RequiresRestart = true, Level = SettingLevel.Advanced, Keywords = "pac wpad automatic",
    };
    public static readonly Setting<HttpsMode> HttpsMode = new("network.https", Network, "Encrypted connections (HTTPS)", "Tries every site with encryption first. Devices in your own network are left alone.", Core.HttpsMode.Prefer)
    {
        Choices = [new(Core.HttpsMode.Off, "Open addresses as they are"), new(Core.HttpsMode.Prefer, "Prefer encryption"), new(Core.HttpsMode.Only, "Ask before opening without it")], Keywords = "tls ssl https-only https-first secure",
    };
    public static readonly Setting<SecureDnsMode> SecureDns = new("network.secureDns", Network, "Encrypted names (secure DNS)", "Hides from your network which sites you look up. The chosen server sees them instead.", SecureDnsMode.Automatic)
    {
        Choices = [new(SecureDnsMode.Automatic, "When your provider supports it"), new(SecureDnsMode.Off, "Never, use Windows"), new(SecureDnsMode.Prefer, "Prefer the server below"), new(SecureDnsMode.Only, "Only the server below")], RequiresRestart = true, Keywords = "doh dns-over-https resolver",
    };
    public static readonly Setting<string> SecureDnsServer = new("network.secureDnsServer", Network, "Server for encrypted names", "The address of a DNS-over-HTTPS server.", "https://cloudflare-dns.com/dns-query") { IsValid = Core.SecureDns.IsServer, RequiresRestart = true, Level = SettingLevel.Advanced, Keywords = "doh cloudflare quad9 google adguard" };
    public static readonly Setting<bool> PredictNavigation = new("network.predict", Network, "Load pages ahead", "Lets Chromium fetch what a page expects you to open next. Faster, but sites learn about pages you never opened.", true) { RequiresRestart = true, Keywords = "preload prefetch prerender prediction" };
    public static readonly Setting<bool> EngineBackgroundTraffic = new("network.background", Network, "Background connections of the engine", "Chromium updates some of its own parts and lists while no page needs it.", true) { RequiresRestart = true, Level = SettingLevel.Expert, Keywords = "component updates telemetry" };
    public static readonly Setting<bool> UseHttp2 = new("network.http2", Network, "Use HTTP/2", "Turn it off only to look for a fault. Pages load more slowly without it.", true) { RequiresRestart = true, Level = SettingLevel.Expert, Keywords = "h2" };
    public static readonly Setting<bool> LogNextStart = new("network.logNextStart", Network, "Record a network log at the next start", "Switched on the network page, for one run only.", false) { IsStructured = true };
    public static readonly Setting<bool> UseQuic = new("network.quic", Network, "Use HTTP/3 (QUIC)", "Faster on most connections. Turn it off if sites stall on a network that blocks it.", true) { RequiresRestart = true, Level = SettingLevel.Advanced, Keywords = "udp http3" };

    public static readonly Setting<string> EngineFlags = new("developer.flags", Developer, "Experiments", "Chosen on the experiments page.", "") { IsStructured = true, IsValid = value => value.Length == 0 || value.Split(',').All(id => EngineFlag.All.Any(f => f.Id == id)), RequiresRestart = true };
    public static readonly Setting<bool> RemoteDebugging = new("developer.remoteDebugging", Developer, "Remote debugging", "Lets development tools on this PC control the browser through the port below. Keep it off unless you need it right now.", false)
    {
        RequiresRestart = true, Level = SettingLevel.Expert, Keywords = "cdp port chrome devtools protocol automation",
        Warning = "Every program on this PC can then read all open pages of this profile, use the accounts you are signed in to and see what you type, without asking. Other computers cannot connect. eWeb reminds you at each start while it is on.",
    };
    public static readonly Setting<int> DebuggingPort = new("developer.debuggingPort", Developer, "Port for remote debugging", "Only programs on this PC can connect to it.", 9222) { Choices = [new(9222, "9222"), new(9223, "9223"), new(9333, "9333")], Minimum = 1024, Maximum = 65535, IsValid = port => port is >= 1024 and <= 65535, RequiresRestart = true, Level = SettingLevel.Expert, Keywords = "cdp" };
    public static readonly Setting<bool> RecordNetwork = new("developer.recordNetwork", Developer, "Record requests for the network sniffer", "Keeps the latest requests of each open tab in memory, so streams that started before you opened the sniffer are listed too. Nothing is written to disk.", true) { Level = SettingLevel.Advanced, Keywords = "m3u8 mp4 stream media har" };

    public static readonly Setting<string> AddonCatalog = new("addons.catalog", Addons, "Address of an add-on catalogue", "An https address of a catalogue file. Its add-ons appear next to the built-in ones. eWeb contacts it only when you open the add-ons page.", "")
    {
        IsValid = value => value.Length == 0 || (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https"), Level = SettingLevel.Advanced, Keywords = "extensions marketplace store repository",
    };

    public static readonly Setting<bool> AddonDeveloperMode = new("addons.developer", Addons, "Developer mode", "Lets you load an add-on from a folder while you are writing it.", false) { Level = SettingLevel.Advanced, Keywords = "extensions unpacked" };

    public static IReadOnlyList<SettingDefinition> All { get; } =
        [.. typeof(BrowserSettings).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => typeof(SettingDefinition).IsAssignableFrom(f.FieldType))
            .Select(f => (SettingDefinition)f.GetValue(null)!)];

    public static SettingDefinition? Find(string key) => All.FirstOrDefault(s => s.Key == key);
}

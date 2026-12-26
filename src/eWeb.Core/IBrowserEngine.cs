namespace eWeb.Core;

public enum EngineState { NotStarted, Starting, Ready, Failed, Stopped }

/// <param name="ChromiumVersion">The version actually found on this PC, as reported by the engine.</param>
public sealed record EngineInfo(string Name, string ChromiumVersion);

/// <summary>
/// The boundary between eWeb and whichever Chromium distribution hosts pages.
/// Nothing outside the engine project may reference engine-specific types.
/// One engine serves one browser profile. All members belong to the UI thread.
/// </summary>
public interface IBrowserEngine
{
    EngineState State { get; }
    EngineInfo? Info { get; }

    /// <exception cref="EngineStartException">The engine is missing or could not start.</exception>
    Task StartAsync();

    /// <summary>Creates an independent page host that opens <paramref name="initialAddress"/> once it is placed in a window.</summary>
    IBrowserView CreateView(Uri initialAddress, bool isPrivate);

    /// <summary>The look that websites are told the user prefers. <see cref="PageColorScheme.Theme"/> counts as that of Windows here.</summary>
    PageColorScheme PageColors { get; set; }

    /// <summary>The hosts shown in pages that are not private, each once.</summary>
    IReadOnlyCollection<string> OpenHosts { get; }

    /// <summary>A page that is not private opened another address or closed.</summary>
    event EventHandler? PagesChanged;

    Task<ISiteData> OpenDataAsync();

    Task<IAddonHost> OpenAddonsAsync();

    /// <summary>The experiments that the running engine was started with, whatever the settings say now.</summary>
    IReadOnlyList<EngineFlag> ActiveFlags { get; }

    /// <summary>The experiments were turned off at the start, because eWeb did not survive the last one with them.</summary>
    bool HasResetFlags { get; }

    /// <summary>What pages received, as far as requests are recorded.</summary>
    NetworkUsage Usage { get; }

    /// <summary>Ends the process of one or more pages at once. They can be loaded again.</summary>
    /// <returns>False if this is not such a process, or no longer.</returns>
    Task<bool> EndPageProcessAsync(int id);

    /// <summary>The processes of the engine, with the pages that each of them runs.</summary>
    Task<IReadOnlyList<ProcessUse>> GetProcessesAsync();

    /// <summary>Something wants to save a file. Nobody listening means no.</summary>
    event EventHandler<DownloadOffer>? DownloadOffered;

    /// <summary>Something about the engine that the user should act on. Raised once for each.</summary>
    event EventHandler<EngineAdvice>? Advised;

    /// <summary>Windows installed a newer engine, with its security fixes, that is used after a restart.</summary>
    bool IsUpdateReady { get; }

    /// <summary>Fetches an address as a file and offers it through <see cref="DownloadOffered"/>.</summary>
    /// <exception cref="DownloadException">There is nothing to download there.</exception>
    Task DownloadAsync(Uri address, Uri? page, bool isPrivate);

    /// <summary>Shows a page of an add-on, such as its popup or its options.</summary>
    IAddonView CreateAddonView(Uri address);

    /// <summary>Closes remaining views and waits for the engine's processes to release their files.</summary>
    Task StopAsync();
}

[Flags]
public enum CaptureDevices { None = 0, Camera = 1, Microphone = 2 }

/// <param name="Kind">What the process is for, such as Renderer or Gpu.</param>
/// <param name="Memory">Bytes that no other process shares.</param>
/// <param name="Pages">Pages with at least one frame in this process. A process can serve several.</param>
public sealed record ProcessUse(int Id, string Kind, long Memory, IReadOnlyList<IBrowserView> Pages);

/// <param name="Png">The bytes of a PNG file.</param>
/// <param name="IsCut">The page is longer than a picture can be, so only its beginning is there.</param>
public sealed record PagePicture(byte[] Png, bool IsCut);

/// <summary>Something a page was asked to do failed. The message is meant for the user.</summary>
public sealed class PageActionException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class EngineStartException(string message, Exception inner) : Exception(message, inner)
{
    /// <summary>The engine is not installed on this PC.</summary>
    public bool IsMissing { get; init; }
}

public enum EngineAdvice
{
    UpdateReady,

    /// <summary>The process that uses the graphics card ended several times within minutes.</summary>
    GraphicsFailing,
}

/// <summary>One web page host. All members and events belong to the UI thread.</summary>
public interface IBrowserView : IDisposable
{
    /// <summary>The native UI element to place in a window (a WPF element for the current engine).</summary>
    object Element { get; }

    bool IsPrivate { get; }
    Uri? Address { get; }
    string Title { get; }
    bool IsLoading { get; }
    bool CanGoBack { get; }
    bool CanGoForward { get; }
    bool IsAudible { get; }
    bool IsMuted { get; set; }
    bool IsFullScreen { get; }

    /// <summary>1.0 is 100%.</summary>
    double Zoom { get; set; }

    /// <summary>What the page reads as the name of the browser. Empty for the engine's own. Applies from the next page on.</summary>
    string UserAgent { get; set; }

    /// <summary>What a developer simulates for this page. While anything is, its requests are recorded whatever the settings say.</summary>
    PageTest Test { get; set; }

    /// <summary>How large a page with a simulated size is drawn, from 0 to 1.</summary>
    double TestScale { get; set; }

    /// <summary>The HTML as the server sent it. Nothing is loaded again.</summary>
    /// <returns>Null if the engine does not have it any more, or if this is not a text.</returns>
    Task<string?> GetSourceAsync();

    /// <summary>Runs a JavaScript expression in the current page and returns its JSON-encoded result.</summary>
    Task<string?> RunScriptAsync(string script) => Task.FromResult<string?>(null);

    /// <summary>What the page is recording from right now.</summary>
    CaptureDevices Capturing { get; }

    /// <summary>Whether the page stands still to save power.</summary>
    bool IsAsleep { get; }

    /// <summary>Stops a page that nobody sees. It wakes up by itself when it is shown.</summary>
    /// <returns>False when the engine refused, for example because the page is visible.</returns>
    Task<bool> SleepAsync();

    void Wake();

    /// <returns>A JPEG picture of the visible page, or null if there is none.</returns>
    Task<byte[]?> CaptureAsync();

    /// <summary>Takes a sharp picture for the user, of what is visible or of the whole page.</summary>
    /// <exception cref="PageActionException">The engine could not do it.</exception>
    Task<PagePicture> TakePictureAsync(bool wholePage);

    /// <summary>Writes the page as a PDF file.</summary>
    /// <exception cref="PageActionException">The engine could not do it.</exception>
    Task SavePdfAsync(string path);

    /// <summary>PNG bytes, or null when the site has no icon.</summary>
    byte[]? Favicon { get; }

    /// <summary>The address under the pointer, or empty.</summary>
    string StatusText { get; }

    ConnectionSecurity Security { get; }
    FindStatus? FindStatus { get; }

    /// <summary>What eWeb Shield stopped on the current page, newest last. Only the latest are listed.</summary>
    IReadOnlyList<BlockedRequest> Blocked { get; }

    int BlockedCount { get; }

    event EventHandler? StateChanged;
    event EventHandler<PageNotice>? NoticeRaised;

    /// <summary>The page showed a new address successfully, including moves within the same document.</summary>
    event EventHandler<Uri>? Visited;

    /// <summary>The page opened a link in a new tab or window. The receiver must place the new page in a window or dispose it.</summary>
    event EventHandler<NewPageRequest>? NewPageRequested;

    event EventHandler<PageContextMenu>? ContextMenuRequested;

    /// <summary>A script closed a page it was allowed to close.</summary>
    event EventHandler? CloseRequested;

    /// <summary>The address turned out to be a file, and there is no page behind it.</summary>
    event EventHandler? OnlyDownloaded;

    /// <summary>Keyboard focus moved into the page.</summary>
    event EventHandler? Focused;

    /// <summary>The page wants something that needs a decision. Nobody listening means no.</summary>
    event EventHandler<PermissionRequest>? PermissionRequested;

    /// <summary>The form field the user turned to, or null when they left it.</summary>
    event EventHandler<FormField?>? FieldChanged;

    /// <summary>A server or the proxy wants a name and password before it answers. Nobody listening means no.</summary>
    event EventHandler<SignInRequest>? SignInRequested;

    /// <summary>Opens the address that was refused for lack of encryption, and remembers the site until eWeb closes.</summary>
    void OpenWithoutEncryption(Uri address);

    event EventHandler<SubmittedLogin>? LoginSubmitted;

    /// <summary>A page shows a sign-in form. The field has no kind, only the document.</summary>
    event EventHandler<FormField>? FormsReady;

    /// <returns>False when the page has moved on, belongs to another site or has no matching field.</returns>
    Task<bool> FillAsync(FormField field, IReadOnlyDictionary<FieldKind, string> values, bool submits);

    /// <summary>What the page in front stored through scripts.</summary>
    Task<IReadOnlyList<PageStorageItem>> GetStorageAsync();

    Task DeleteStorageAsync(PageStorageItem item);

    /// <returns>The readable text of the page in front, or null if it has none.</returns>
    Task<Article?> GetArticleAsync();

    /// <summary>Shows the main video of the page in a small window above all others, or brings it back.</summary>
    /// <returns>False when the page has no video that allows it.</returns>
    Task<bool> TogglePictureInPictureAsync();

    /// <summary>Whether texts of the page in front were replaced by a translation.</summary>
    bool IsTranslated { get; }

    /// <summary>Lists the visible texts of the page in front, after undoing an earlier translation.</summary>
    Task<IReadOnlyList<string>> GetTextsAsync();

    /// <summary>Replaces some of the texts that <see cref="GetTextsAsync"/> listed.</summary>
    Task ReplaceTextsAsync(int first, IReadOnlyList<string> texts);

    Task RestoreTextsAsync();

    /// <summary>What the page loaded, while recording is on.</summary>
    NetworkLog Network { get; }

    /// <returns>Null when the engine no longer has the body.</returns>
    Task<byte[]?> GetBodyAsync(NetworkEntry entry);

    void Navigate(Uri address);
    void GoBack();
    void GoForward();
    void Reload(bool ignoreCache);
    void StopLoading();
    void Focus();

    Task FindAsync(string text, bool matchCase);
    void FindNext(bool backwards);
    void StopFinding();

    void Print();
    void ShowDeveloperTools();
}

/// <param name="Address">Where the new page is heading, for display until it loads.</param>
public sealed record NewPageRequest(IBrowserView Page, Uri? Address, bool IsUserInitiated, bool InBackground = false, bool IsDialog = false);

/// <param name="IsProxy">The proxy asks, not the site.</param>
public sealed class SignInRequest(Uri address, bool isProxy, Action<string?, string?> complete)
{
    public Uri Address { get; } = address;
    public bool IsProxy { get; } = isProxy;
    public bool IsAnswered { get; private set; }

    /// <param name="name">Null to go on without signing in.</param>
    public void Answer(string? name, string? password)
    {
        if (IsAnswered) return;
        IsAnswered = true;
        complete(name, password);
    }
}

public sealed record FindStatus(int ActiveMatch, int MatchCount);

public enum SecurityLevel
{
    /// <summary>Nothing to judge yet, or not a web page.</summary>
    None,
    Secure,

    /// <summary>The connection is not encrypted, or the page mixes in content that is not.</summary>
    NotSecure,
}

public sealed record ConnectionSecurity(SecurityLevel Level, SiteCertificate? Certificate = null)
{
    public static ConnectionSecurity None { get; } = new(SecurityLevel.None);
}

public sealed record SiteCertificate(string Subject, string Issuer, DateTimeOffset ValidFrom, DateTimeOffset ValidTo, string Protocol, string Cipher);

/// <summary>An engine context menu the shell draws itself. <see cref="Complete"/> must be called exactly once.</summary>
public sealed class PageContextMenu(IReadOnlyList<PageMenuItem> items, Uri? link, Uri? media, string selection, Action<int?> complete)
{
    private bool _completed;

    public IReadOnlyList<PageMenuItem> Items { get; } = items;
    public Uri? Link { get; } = link;
    public Uri? Media { get; } = media;
    public string Selection { get; } = selection;

    /// <param name="commandId">The chosen engine command, or null when the menu was dismissed or eWeb handled the choice.</param>
    public void Complete(int? commandId)
    {
        if (_completed) return;
        _completed = true;
        complete(commandId);
    }
}

/// <param name="Name">A stable engine name such as "copy", independent of language.</param>
public sealed record PageMenuItem(int CommandId, string Name, string Label, string Shortcut, bool IsEnabled, bool IsChecked, bool IsSeparator, IReadOnlyList<PageMenuItem> Children);

public enum PageNoticeKind
{
    LoadFailed,
    CertificateRejected,
    PageCrashed,
    NavigationBlocked,
    PermissionDenied,
    ClientCertificateDeclined,

    /// <summary>A filter rule forbids the page itself.</summary>
    PageBlocked,

    /// <summary>The site has no working encryption, and the user wants to be asked first.</summary>
    EncryptionUnavailable,

    /// <summary>The page wanted to open another one that the user did not ask for. The address is that of the other page, if it is known.</summary>
    PopupBlocked,

    /// <summary>The user clicked Install on the Chrome Web Store; eWeb should download and install the extension itself.</summary>
    StoreInstall,
}

/// <summary>Prevents a WebView2 tab's JavaScript window.close() from bubbling WM_CLOSE to the host browser window.</summary>
public static class PageCloseGuard
{
    private static long _suppressUntil;
    public static void SuppressHostClose(int milliseconds = 1500) => Volatile.Write(ref _suppressUntil, Environment.TickCount64 + milliseconds);
    public static bool IsHostCloseSuppressed => Environment.TickCount64 < Volatile.Read(ref _suppressUntil);
}

/// <summary>Something the page attempted or suffered that the user should be told about.</summary>
public sealed record PageNotice(PageNoticeKind Kind, string Message, Uri? Address = null)
{
    /// <summary>True when there is no usable page left to show.</summary>
    public bool ReplacesPage => Kind is PageNoticeKind.LoadFailed or PageNoticeKind.CertificateRejected or PageNoticeKind.PageCrashed or PageNoticeKind.PageBlocked or PageNoticeKind.EncryptionUnavailable;
}

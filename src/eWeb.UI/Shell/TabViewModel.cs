using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using eWeb.Core;
using eWeb.Security;
using eWeb.UI.Controls;

namespace eWeb.UI.Shell;

public enum TabContent
{
    /// <summary>The page has not been loaded yet, or was unloaded to save memory.</summary>
    Unloaded,
    Page,
    Internal,
    Problem,
}

/// <summary>One tab. The web page behind it is created only when the tab is first shown.</summary>
public sealed partial class TabViewModel : ObservableObject, IDisposable
{
    public static readonly Uri NewTabAddress = new("eweb://newtab");

    private Uri? _retryAddress;
    private bool _hasPageBehindProblem;
    private bool _isMuted;
    private double _zoom;
    private byte[]? _faviconBytes;
    private bool _hasShownSomething;
    private SignInRequest? _signIn;
    private readonly HashSet<(string Origin, SitePermission Kind)> _allowed = [];

    // Steps between websites and pages of eWeb itself, which Chromium knows nothing about. The page that was left is loaded again.
    private readonly List<Uri> _back = [];
    private readonly List<Uri> _ahead = [];

    public TabViewModel(ProfileContext context, bool isPrivate, TabState state)
    {
        Context = context;
        IsPrivate = isPrivate;
        Id = state.Id;
        Address = new Uri(state.Address);
        Title = state.Title.Length > 0 ? state.Title : DefaultTitle(Address);
        IsPinned = state.IsPinned;
        _isMuted = state.IsMuted;
        _zoom = state.Zoom;
        ParentId = state.ParentId;
        IsFolded = state.IsFolded;
        UserAgent = state.UserAgent;
        Prompts = new TabPrompts(this);
        if (InternalPages.IsInternal(Address)) ShowInternal(Address);
    }

    /// <summary>Wraps a page that another page opened.</summary>
    public TabViewModel(ProfileContext context, IBrowserView view, Uri? address) : this(context, view.IsPrivate, new TabState((address ?? new Uri("about:blank")).AbsoluteUri, ""))
    {
        Attach(view);
        Content = TabContent.Page;
    }

    public Guid Id { get; }
    public ProfileContext Context { get; }
    public bool IsPrivate { get; }

    /// <summary>The window showing this tab. Changes when the tab is moved.</summary>
    public BrowserWindowViewModel? Owner { get; set; }

    /// <summary>The text that the reader shows in this tab. Set before the tab is shown.</summary>
    public Article? Article { get; init; }

    public IBrowserView? View { get; private set; }
    public DateTimeOffset LastActive { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>The tab it came from. Only means something inside the same window.</summary>
    public Guid? ParentId { get; set; }

    /// <summary>The rule that last decided about the group of this tab.</summary>
    internal string? AppliedRule { get; set; }

    /// <summary>What the page reads as the name of the browser, or empty for the truth.</summary>
    public string UserAgent { get; private set; } = "";

    [ObservableProperty] public partial TabGroupViewModel? Group { get; set; }
    [ObservableProperty] public partial int Depth { get; set; }
    [ObservableProperty] public partial bool HasChildren { get; set; }
    [ObservableProperty] public partial bool IsFolded { get; set; }
    [ObservableProperty] public partial bool IsSelected { get; set; }

    /// <summary>How many tabs this one stands for, when its group is stacked. Otherwise zero.</summary>
    [ObservableProperty] public partial int StackCount { get; set; }

    /// <summary>On screen: the active tab and whatever shares a split view with it.</summary>
    [ObservableProperty] public partial bool IsShown { get; set; }

    [ObservableProperty] public partial bool IsInSplit { get; set; }
    [ObservableProperty] public partial bool IsAsleep { get; private set; }
    [ObservableProperty] public partial CaptureDevices Capturing { get; private set; }

    /// <summary>How the page looked when it was last visible.</summary>
    [ObservableProperty] public partial ImageSource? Picture { get; private set; }

    [ObservableProperty] public partial Uri Address { get; private set; }
    [ObservableProperty] public partial string Title { get; private set; }
    [ObservableProperty] public partial ImageSource? Favicon { get; private set; }
    [ObservableProperty] public partial string Glyph { get; private set; } = "\uE774";
    [ObservableProperty] public partial TabContent Content { get; private set; }
    [ObservableProperty] public partial object? Element { get; private set; }
    [ObservableProperty] public partial bool IsLoading { get; private set; }
    [ObservableProperty] public partial bool IsAudible { get; private set; }
    [ObservableProperty] public partial bool IsActive { get; set; }
    [ObservableProperty] public partial bool IsPinned { get; set; }
    [ObservableProperty] public partial string ProblemMessage { get; private set; } = "";

    /// <summary>The problem is only that the site has no encryption.</summary>
    [ObservableProperty] public partial bool CanOpenPlain { get; private set; }
    [ObservableProperty] public partial string Notice { get; set; } = "";

    /// <summary>The page that the notice is about, if this one was kept from opening it. Without a known address it is that of this page.</summary>
    [ObservableProperty] public partial Uri? BlockedPopup { get; private set; }

    /// <summary>The site whose popups the user was already told about. After that only the Shield button counts duplicates.</summary>
    private string _popupSite = "";
    private string _popupTarget = "";

    partial void OnNoticeChanged(string value) => BlockedPopup = null;
    [ObservableProperty] public partial string StatusText { get; private set; } = "";
    [ObservableProperty] public partial ConnectionSecurity Security { get; private set; } = ConnectionSecurity.None;
    [ObservableProperty] public partial FindStatus? FindStatus { get; private set; }
    [ObservableProperty] public partial bool IsFullScreen { get; private set; }

    /// <summary>Requests eWeb Shield stopped on the current page.</summary>
    [ObservableProperty] public partial int BlockedCount { get; private set; }

    /// <summary>Questions from the page or about it.</summary>
    public TabPrompts Prompts { get; }

    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            if (!SetProperty(ref _isMuted, value)) return;
            if (View is not null) View.IsMuted = value;
        }
    }

    public double Zoom
    {
        get => _zoom;
        set
        {
            value = Math.Clamp(Math.Round(value, 2), 0.25, 5);
            if (View is not null) View.Zoom = value;
            SetProperty(ref _zoom, value);
        }
    }

    public bool CanGoBack => _hasPageBehindProblem || (View?.CanGoBack ?? false) || _back.Count > 0;
    public bool CanGoForward => (View?.CanGoForward ?? false) || _ahead.Count > 0;

    /// <summary>The page loaded, or history moved, so commands need re-evaluating.</summary>
    public event EventHandler? NavigationChanged;

    /// <summary>A page finished loading.</summary>
    public event EventHandler? Loaded;

    public event EventHandler? PageFocused;

    /// <summary>The form field the user turned to, or null when they left it.</summary>
    public event EventHandler<FormField?>? FieldChanged;

    public event EventHandler<PageContextMenu>? ContextMenuRequested;

    public void Open(Uri address)
    {
        if (InternalPages.IsInternal(address) || NavigationPolicy.IsAllowed(address.AbsoluteUri, isMainFrame: true))
        {
            _ahead.Clear();
            if (Content != TabContent.Unloaded && (View is null || InternalPages.IsInternal(address)) && Current is var current && current != address)
            {
                _back.Add(current);
                if (_back.Count > MaxSteps) _back.RemoveAt(0);
            }
        }
        OpenNow(address);
    }

    private const int MaxSteps = 50;

    private Uri Current => Content == TabContent.Problem ? _retryAddress ?? Address : Address;

    private void OpenNow(Uri address)
    {
        Notice = "";
        if (InternalPages.IsInternal(address))
        {
            CloseView();
            Address = address;
            ShowInternal(address);
            NavigationChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (!NavigationPolicy.IsAllowed(address.AbsoluteUri, isMainFrame: true))
        {
            Notice = $"eWeb does not open {address.Scheme}: addresses.";
            return;
        }

        Address = address;
        ShowPage();
        if (Context.Engine.State != EngineState.Ready)
        {
            ShowProblem("The browser engine is not running.", address);
            return;
        }
        if (View is null) Attach(Context.Engine.CreateView(address, IsPrivate));
        else View.Navigate(address);
        Refresh();
    }

    /// <summary>Loads the page if it has not been loaded yet.</summary>
    public void EnsureLoaded()
    {
        if (Content == TabContent.Unloaded || (Content == TabContent.Internal && Element is null)) Open(Address);
    }

    /// <summary>Frees the page's memory but keeps the tab. Its back and forward history is lost.</summary>
    public void Unload()
    {
        if (Content != TabContent.Page) return;
        CloseView();
        Content = TabContent.Unloaded;
    }

    public async Task SleepAsync()
    {
        if (Content == TabContent.Page && !IsShown && View is { } view && await view.SleepAsync()) Picture = null;
    }

    /// <summary>Takes a picture of the page for the preview, if it is visible.</summary>
    public async Task CaptureAsync()
    {
        if (Content != TabContent.Page || !IsShown || View is not { } view) return;
        if (await view.CaptureAsync() is { } picture && view == View) Picture = Pictures.Decode(picture, 560) ?? Picture;
    }

    /// <summary>What a developer simulates in this tab. Pages of eWeb itself are not affected.</summary>
    [ObservableProperty] public partial PageTest Test { get; set; } = PageTest.None;

    [ObservableProperty] public partial double TestScale { get; set; } = 1;

    partial void OnTestChanged(PageTest value) { if (View is { } view) view.Test = value; }

    partial void OnTestScaleChanged(double value) { if (View is { } view) view.TestScale = value; }

    /// <summary>Loads the page again under another name.</summary>
    public void Identify(string userAgent)
    {
        if (userAgent == UserAgent) return;
        UserAgent = userAgent;
        if (View is { } view) view.UserAgent = userAgent;
        OnPropertyChanged(nameof(UserAgent));
        Reload(ignoreCache: false);
    }

    /// <summary>Lets a site do something for as long as this tab is open.</summary>
    internal void AllowHere(string origin, SitePermission kind)
    {
        _allowed.Add((origin, kind));
        OnPropertyChanged(nameof(HasOwnPermissions));
    }

    public bool HasOwnPermissions => _allowed.Count > 0;

    public void ForgetOwnPermissions()
    {
        _allowed.Clear();
        OnPropertyChanged(nameof(HasOwnPermissions));
    }

    public void GoBack()
    {
        if (!_hasPageBehindProblem && View is not { CanGoBack: true } && _back.Count > 0)
        {
            Step(_back, _ahead);
            return;
        }
        // The failed navigation never replaced the page, so going back only means showing it again.
        if (!_hasPageBehindProblem) View?.GoBack();
        ShowPage();
        Refresh();
    }

    private void Step(List<Uri> from, List<Uri> to)
    {
        var next = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(Current);
        OpenNow(next);
    }

    public void GoForward()
    {
        if (View is not { CanGoForward: true } && _ahead.Count > 0)
        {
            Step(_ahead, _back);
            return;
        }
        ShowPage();
        View?.GoForward();
    }

    public void Reload(bool ignoreCache)
    {
        if (Content == TabContent.Internal) ShowInternal(Address);
        else if (Content == TabContent.Problem || View is null) Open(_retryAddress ?? Address);
        else View.Reload(ignoreCache);
    }

    /// <summary>For an internal page whose name depends on what it shows.</summary>
    internal void SetTitle(string title)
    {
        if (title.Length > 0) Title = title;
    }

    /// <summary>Stores the picture of the site, if the profile knows the site.</summary>
    internal Task KeepIconAsync() => _faviconBytes is { } icon && Address.Scheme is "http" or "https" ? Context.Icons.SaveAsync(Address.Host, icon) : Task.CompletedTask;

    public TabState ToState() => new((Content == TabContent.Problem ? _retryAddress ?? Address : Address).AbsoluteUri, Title)
    {
        Id = Id, IsPinned = IsPinned, IsMuted = IsMuted, Zoom = Zoom, GroupId = Group?.Id, ParentId = ParentId, IsFolded = IsFolded, UserAgent = UserAgent,
    };

    public void Dispose()
    {
        CloseView();
        ClosePage();
    }

    private void Attach(IBrowserView view)
    {
        View = view;
        view.IsMuted = _isMuted;
        view.Zoom = _zoom;
        if (UserAgent.Length > 0) view.UserAgent = UserAgent;
        (view.TestScale, view.Test) = (TestScale, Test);
        view.StateChanged += OnStateChanged;
        view.NoticeRaised += OnNotice;
        view.Visited += OnVisited;
        view.NewPageRequested += OnNewPageRequested;
        view.CloseRequested += OnCloseRequested;
        view.OnlyDownloaded += OnOnlyDownloaded;
        view.ContextMenuRequested += OnContextMenuRequested;
        view.Focused += OnFocused;
        view.SignInRequested += OnSignInRequested;
        view.PermissionRequested += OnPermissionRequested;
        view.FieldChanged += OnFieldChanged;
        view.LoginSubmitted += OnLoginSubmitted;
        view.FormsReady += OnFormsReady;
        Element = view.Element;
    }

    private void CloseView()
    {
        if (View is not { } view) return;
        View = null;
        Element = null;
        view.StateChanged -= OnStateChanged;
        view.NoticeRaised -= OnNotice;
        view.Visited -= OnVisited;
        view.NewPageRequested -= OnNewPageRequested;
        view.CloseRequested -= OnCloseRequested;
        view.OnlyDownloaded -= OnOnlyDownloaded;
        view.ContextMenuRequested -= OnContextMenuRequested;
        view.Focused -= OnFocused;
        view.SignInRequested -= OnSignInRequested;
        _signIn?.Answer(null, null);
        _signIn = null;
        view.PermissionRequested -= OnPermissionRequested;
        view.FieldChanged -= OnFieldChanged;
        view.LoginSubmitted -= OnLoginSubmitted;
        view.FormsReady -= OnFormsReady;
        FieldChanged?.Invoke(this, null);
        Prompts.Clear();
        view.Dispose();
        IsLoading = IsAudible = IsFullScreen = IsAsleep = _hasPageBehindProblem = false;
        Capturing = CaptureDevices.None;
        FindStatus = null;
        BlockedCount = 0;
        StatusText = "";
        Security = ConnectionSecurity.None;
    }

    private void ClosePage()
    {
        if (Content != TabContent.Internal) return;
        (Element as IDisposable)?.Dispose();
        Element = null;
    }

    private void ShowInternal(Uri address)
    {
        var page = InternalPages.Find(address);
        ClosePage();
        Picture = null;
        Title = page.Title;
        Glyph = page.Glyph;
        Favicon = null;
        // A page may need its window, which a tab only has once it is placed in one.
        if (Owner is not null) Element = page.Create(this);
        Content = TabContent.Internal;
        _hasShownSomething = true;
    }

    private void ShowPage()
    {
        _hasPageBehindProblem = false;
        if (Content == TabContent.Internal) { ClosePage(); Glyph = "\uE774"; }
        Content = TabContent.Page;
    }

    public void OpenWithoutEncryption()
    {
        if (!CanOpenPlain || View is not { } view || _retryAddress is not { } address) return;
        ShowPage();
        view.OpenWithoutEncryption(address);
        Refresh();
    }

    private void OnSignInRequested(object? sender, SignInRequest request)
    {
        _signIn = request;
        // A page that nobody sees has to wait with its question.
        if (IsShown) AskToSignIn();
    }

    private void AskToSignIn()
    {
        if (_signIn is not { } request) return;
        _signIn = null;
        if (request.IsAnswered) return;
        var place = request.Address.IsDefaultPort ? request.Address.Host : request.Address.Authority;
        var account = Owner?.Shell.Dialogs.AskAccount(request.IsProxy ? "Sign in to the proxy" : $"Sign in to {place}",
            (request.IsProxy ? $"The proxy {place} wants a name and password before it lets eWeb through. eWeb forgets them when it closes." : "The site asks for a name and password.")
            + (request.Address.Scheme == "https" ? "" : " They are sent without encryption."), "Sign in");
        request.Answer(account?.Name, account?.Password);
    }

    private void ShowProblem(string message, Uri? address)
    {
        CanOpenPlain = false;
        _retryAddress = address;
        _hasPageBehindProblem = View?.Address is { } current && current != address && current.Scheme != "about";
        ProblemMessage = message;
        Content = TabContent.Problem;
        if (address is not null)
        {
            Address = address;
            Title = DefaultTitle(address);
        }
        Favicon = null;
        _faviconBytes = null;
        Security = ConnectionSecurity.None;
        NavigationChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        var finished = IsLoading && !View!.IsLoading;
        Refresh();
        if (finished) Loaded?.Invoke(this, EventArgs.Empty);
    }

    private void Refresh()
    {
        if (View is not { } view) return;
        IsLoading = view.IsLoading;
        IsAudible = view.IsAudible;
        IsFullScreen = view.IsFullScreen;
        IsAsleep = view.IsAsleep;
        Capturing = view.Capturing;
        StatusText = view.StatusText;
        FindStatus = view.FindStatus;
        BlockedCount = view.BlockedCount;
        if (_zoom != view.Zoom) { _zoom = view.Zoom; OnPropertyChanged(nameof(Zoom)); }

        // While a problem is shown, the tab describes the failed page rather than the one behind it.
        if (Content == TabContent.Page)
        {
            if (view.Address is { } address) Address = address;
            if (BlockedPopup is not null && SiteOrigin.Of(Address) != _popupSite) Notice = "";
            if (view.Title.Length > 0 && view.Title != Title && !view.IsLoading && !IsPrivate) _ = Context.History.UpdateTitleAsync(Address, view.Title);
            Title = view.Title.Length > 0 ? view.Title : DefaultTitle(Address);
            Security = view.Security;
            if (!ReferenceEquals(_faviconBytes, view.Favicon))
            {
                _faviconBytes = view.Favicon;
                Favicon = Pictures.Decode(_faviconBytes);
                if (!IsPrivate) _ = KeepIconAsync();
            }
        }
        NavigationChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnNotice(object? sender, PageNotice notice)
    {
        // A crashed page cannot be reused. Reloading creates a new one.
        if (notice.Kind == PageNoticeKind.PageCrashed) CloseView();
        if (notice.ReplacesPage)
        {
            ShowProblem(notice.Message, notice.Address);
            CanOpenPlain = notice is { Kind: PageNoticeKind.EncryptionUnavailable, Address: not null };
        }
        else if (notice.Kind == PageNoticeKind.PopupBlocked)
        {
            var site = SiteOrigin.Of(Address) ?? "";
            var target = notice.Address?.AbsoluteUri ?? "";
            if (site == _popupSite && target == _popupTarget && BlockedPopup is null) return;
            _popupSite = site;
            _popupTarget = target;
            Notice = notice.Message;
            BlockedPopup = notice.Address is { Scheme: "http" or "https" } address ? address : Address;
        }
        else if (notice.Kind == PageNoticeKind.StoreInstall && notice.Address is { } storeUrl)
        {
            Notice = notice.Message;
            _ = InstallFromStoreAsync(storeUrl);
        }
        else Notice = notice.Message;
    }

    private async Task InstallFromStoreAsync(Uri storeUrl)
    {
        try
        {
            using var package = await Context.Addons.PrepareChromeWebStoreAsync(storeUrl.AbsoluteUri, CancellationToken.None);
            await Context.Addons.InstallAsync(package);
            Notice = $"Installed \"{package.Manifest.Name}\" from Chrome Web Store.";
        }
        catch (AddonException ex)
        {
            Notice = ex.Message;
        }
    }

    /// <summary>Opens the page after all.</summary>
    public void OpenBlockedPopup()
    {
        if (BlockedPopup is not { } address) return;
        Notice = "";
        Owner?.OpenLink(this, address, activate: true);
    }

    /// <summary>Lets this site open whatever it wants from now on.</summary>
    public void AllowPopups()
    {
        Notice = "";
        if (SiteOrigin.Of(Address) is { } origin) _ = Context.Permissions.SetAsync(SitePermission.Popups, origin, PermissionDecision.Allow, isTemporary: false, IsPrivate);
    }

    private async void OnVisited(object? sender, Uri address)
    {
        _hasShownSomething = true;
        // The user followed a link, so what was ahead no longer is.
        if (View is { CanGoBack: true }) _ahead.Clear();
        if (IsPrivate) return;
        await Context.History.RecordVisitAsync(address, View?.Title ?? "");
        // On a site that was never visited before, the picture may have come too early to be kept.
        await KeepIconAsync();
    }

    private void OnNewPageRequested(object? sender, NewPageRequest request)
    {
        if (Owner is { } owner) owner.AddOpenedPage(this, request);
        else request.Page.Dispose();
    }

    private void OnCloseRequested(object? sender, EventArgs e)
    {
        if (!_hasShownSomething && Owner is { Tabs.Count: > 1 } owner) owner.Discard(this);
        else if (Owner is { Tabs.Count: 1 }) OpenNow(NewTabAddress);
        else Owner?.CloseTab(this);
    }

    private void OnOnlyDownloaded(object? sender, EventArgs e)
    {
        // A tab that a link opened only for this file has done its work. Any other goes back to where it was.
        if (!_hasShownSomething && Owner is { Tabs.Count: > 1 } owner) owner.Discard(this);
        else OpenNow(NewTabAddress);
    }

    private void OnContextMenuRequested(object? sender, PageContextMenu menu)
    {
        if (ContextMenuRequested is null) menu.Complete(null);
        else ContextMenuRequested.Invoke(this, menu);
    }

    private void OnPermissionRequested(object? sender, PermissionRequest request)
    {
        if (_allowed.Contains((request.Origin, request.Kind))) request.Answer(true);
        else Prompts.Add(request);
    }

    partial void OnIsShownChanged(bool value)
    {
        if (value) AskToSignIn();
        if (!value || !IsAsleep) return;
        View?.Wake();
        IsAsleep = false;
    }
    private void OnFieldChanged(object? sender, FormField? field) => FieldChanged?.Invoke(this, field);
    private void OnLoginSubmitted(object? sender, SubmittedLogin login) => _ = Prompts.OfferToSaveAsync(login);
    private void OnFormsReady(object? sender, FormField field) => _ = FillViewModel.FillOnLoadAsync(this, field);

    private void OnFocused(object? sender, EventArgs e) => PageFocused?.Invoke(this, EventArgs.Empty);

    private static string DefaultTitle(Uri address) =>
        InternalPages.IsInternal(address) ? InternalPages.Find(address).Title
        : address.Host.Length > 0 ? HostInspector.Inspect(address).DisplayHost : address.AbsoluteUri;
}

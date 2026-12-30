using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Shell;
using System.Windows.Threading;
using eWeb.Core;
using eWeb.UI.Controls;
using eWeb.UI.Shell;

namespace eWeb.UI;

/// <summary>The frame around one <see cref="BrowserWindowViewModel"/>. Holds only what concerns the native window, focus and popups.</summary>
public sealed partial class BrowserWindow : Window
{
    private TabViewModel? _shownTab;
    private Rect _placementBeforeFullScreen;
    private WindowState _stateBeforeFullScreen;
    private bool _isFullScreen;
    private GridLength _snifferHeight = new(300);
    private TabPosition _tabPosition;
    private bool _isToolbarBottom;
    private bool _isSideRight;
    private System.Windows.Controls.Primitives.PlacementMode _popupSide = System.Windows.Controls.Primitives.PlacementMode.Bottom;
    private readonly FrameworkElement[] _toolbarParts;
    private readonly MouseGestures _gestures;
    private long _workspaceId;

    public BrowserWindow(BrowserWindowViewModel viewModel)
    {
        ViewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();
        _toolbarParts = [AddressBar, ReloadButton, DownloadButton, AddonBar, ShieldButton, YouTubeShieldButton, ProfileButton, MenuButton];
        // They are without a parent whenever the toolbar is arranged.
        foreach (var part in _toolbarParts) part.DataContext = viewModel;

        _gestures = new MouseGestures(this, viewModel);
        _gestures.Moved += (_, movement) => ShowGesture(movement);
        _workspaceId = viewModel.Workspace.Id;
        viewModel.AddPlacement = AddPlacement;
        viewModel.PropertyChanged += OnViewModelChanged;
        viewModel.Sniffer.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SnifferViewModel.IsOpen)) ShowSniffer(); };
        viewModel.Side.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SidePanelViewModel.IsOpen)) ShowSidePanel(); };
        viewModel.Side.WidthChanged += (_, _) => { if (SidePanel.Visibility == Visibility.Visible) CurrentSideColumn.Width = new GridLength(ViewModel.Side.Width); };
        viewModel.Context.Settings.Changed += OnSettingChanged;
        viewModel.Context.Keys.Changed += OnKeysChanged;
        var memoryTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(6) };
        memoryTimer.Tick += (_, _) => _ = ViewModel.RefreshMemoryAsync();
        memoryTimer.Start();
        Closed += (_, _) =>
        {
            memoryTimer.Stop();
            viewModel.Context.Settings.Changed -= OnSettingChanged;
            viewModel.Context.Keys.Changed -= OnKeysChanged;
            _gestures.Dispose();
        };
        viewModel.Downloads.List.PropertyChanged += (_, _) => TaskbarInfo.ProgressState = ViewModel.Downloads.List is { ActiveCount: > 0 } list ? list.Progress > 0 ? TaskbarItemProgressState.Normal : TaskbarItemProgressState.Indeterminate : TaskbarItemProgressState.None;
        viewModel.Downloads.AttentionRequested += (_, _) => { if (!IsActive) NativeWindow.Flash(new WindowInteropHelper(this).Handle); };
        viewModel.AddressBarFocusRequested += (_, _) => Dispatcher.BeginInvoke(() => { ShowToolbar(true); AddressBar.FocusText(); }, DispatcherPriority.Input);
        AddressBar.IsKeyboardFocusWithinChanged += (_, _) => ShowToolbar(AddressBar.IsKeyboardFocusWithin);
        viewModel.PageFocusRequested += (_, _) => Dispatcher.BeginInvoke(FocusPage, DispatcherPriority.Input);
        viewModel.Find.FocusRequested += (_, _) => Dispatcher.BeginInvoke(() => { FindBox.Focus(); FindBox.SelectAll(); }, DispatcherPriority.Input);
        viewModel.AddonPageRequested += OnAddonPageRequested;
        viewModel.PopupPageRequested += (_, req) => new PagePopupWindow(req.Page, req.Address, this).Show();
        StateChanged += (_, _) => UpdateFrame();
        LocationChanged += (_, _) => ClosePopups();
        SizeChanged += (_, _) => ClosePopups();
        Deactivated += (_, _) => { ClosePopups(); LinkPopup.IsOpen = false; };
        // Also raised for keys pressed in a web page, before the page sees them.
        PreviewKeyDown += OnShortcut;
        Loaded += (_, _) =>
        {
            Motion.SlideIn(Root, 0, 10, 220);
            _ = ViewModel.RefreshMemoryAsync();
        };
        SourceInitialized += (_, _) => FollowAppearance();
        viewModel.Shell.Appearance.Changed += OnAppearanceChanged;
        Closed += (_, _) => viewModel.Shell.Appearance.Changed -= OnAppearanceChanged;
        FollowActiveTab();
        BuildToolbar();
        PlaceBars();
        UpdateFrame();
    }

    public BrowserWindowViewModel ViewModel { get; }

    private void OnAppearanceChanged(object? sender, EventArgs e)
    {
        FollowAppearance();
        Motion.FadeIn(Root, 220);
    }

    private void FollowAppearance()
    {
        var appearance = ViewModel.Shell.Appearance;
        var hasMaterial = appearance.Material != WindowMaterial.None;
        if (PresentationSource.FromVisual(this) is not HwndSource { CompositionTarget: { } target, Handle: var handle }) return;
        target.BackgroundColor = hasMaterial ? System.Windows.Media.Colors.Transparent : System.Windows.Media.Colors.Black;
        if (!_isFullScreen) WindowChrome.SetWindowChrome(this, CreateChrome());
        NativeWindow.SetMaterial(handle, appearance.Material, appearance.Current.IsDark);
    }

    /// <summary>The part of the window that Windows itself handles, which follows the height of the tabs.</summary>
    private WindowChrome CreateChrome() => new()
    {
        CaptionHeight = (double)FindResource("TitleBarHeight"), ResizeBorderThickness = new Thickness(6), UseAeroCaptionButtons = false, CornerRadius = default,
        // The material only shows where the frame of Windows reaches.
        GlassFrameThickness = ViewModel.Shell.Appearance.Material == WindowMaterial.None ? new Thickness(0, 0, 0, 1) : new Thickness(-1),
    };

    /// <summary>Puts the window where it was, unless that is no longer on any screen.</summary>
    public void RestorePlacement(SavedWindow state)
    {
        if (state.Width < MinWidth || state.Height < MinHeight) return;
        var area = new Rect(state.Left, state.Top, state.Width, state.Height);
        var screens = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var visible = Rect.Intersect(area, screens);
        if (visible.IsEmpty || visible.Width < 120 || visible.Height < 80) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        (Left, Top, Width, Height) = (state.Left, state.Top, state.Width, state.Height);
        if (state.IsMaximized) WindowState = WindowState.Maximized;
    }

    private SavedWindow AddPlacement(SavedWindow state)
    {
        var bounds = _isFullScreen ? _placementBeforeFullScreen : RestoreBounds;
        return bounds.IsEmpty ? state : state with
        {
            Left = bounds.Left, Top = bounds.Top, Width = bounds.Width, Height = bounds.Height,
            IsMaximized = (_isFullScreen ? _stateBeforeFullScreen : WindowState) == WindowState.Maximized,
        };
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BrowserWindowViewModel.ActiveTab)) FollowActiveTab();
        else if (e.PropertyName == nameof(BrowserWindowViewModel.IsFullScreen)) UpdateFullScreen();
        else if (e.PropertyName == nameof(BrowserWindowViewModel.IsFocusMode)) ShowBars();
        else if (e.PropertyName == nameof(BrowserWindowViewModel.Workspace) && _workspaceId != ViewModel.Workspace.Id)
        {
            _workspaceId = ViewModel.Workspace.Id;
            Motion.SlideIn(TabStrip, TabStrip.Orientation == Orientation.Horizontal ? 24 : 0, TabStrip.Orientation == Orientation.Horizontal ? 0 : 18);
        }
    }

    private void FollowActiveTab()
    {
        if (_shownTab is not null)
        {
            _shownTab.PropertyChanged -= OnTabChanged;
            _shownTab.PageFocused -= OnPageFocused;
            _shownTab.ContextMenuRequested -= OnPageMenuRequested;
        }
        _shownTab = ViewModel.ActiveTab;
        if (_shownTab is null) return;
        _shownTab.PropertyChanged += OnTabChanged;
        _shownTab.PageFocused += OnPageFocused;
        _shownTab.ContextMenuRequested += OnPageMenuRequested;
        LinkPopup.IsOpen = false;
        UpdateFullScreen();
    }

    private void OnTabChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(TabViewModel.IsFullScreen): UpdateFullScreen(); break;
            case nameof(TabViewModel.StatusText): LinkPopup.IsOpen = IsActive && _shownTab!.StatusText.Length > 0; break;
            case nameof(TabViewModel.Notice) when _shownTab!.Notice.Length > 0: Motion.SlideIn(NoticeBar, 0, -8); break;
        }
    }

    private void OnPageFocused(object? sender, EventArgs e)
    {
        AddressBar.ClosePopups();
        AddonBar.ClosePopup();
        ShieldButton.ClosePopup();
        YouTubeShieldButton.ClosePopup();
    }

    private void OnAddonPageRequested(object? sender, AddonPageRequest request)
    {
        // The layout may leave out the button of the add-ons, or hide the whole toolbar.
        var anchor = AddonBar.IsVisible ? AddonBar.Anchor : MenuButton.IsVisible ? MenuButton : TitleBar;
        var corner = PresentationSource.FromVisual(anchor)!.CompositionTarget!.TransformFromDevice.Transform(anchor.PointToScreen(new Point(anchor.ActualWidth, anchor.ActualHeight + 6)));
        IAddonView view;
        try { view = ViewModel.Context.Engine.CreateAddonView(request.Address); }
        catch (InvalidOperationException)
        {
            ViewModel.Shell.Dialogs.Inform("The add-on could not be opened", "The browser engine is not running.");
            return;
        }
        var window = new AddonWindow(view, request.Name, request.IsOptions, this, corner);
        window.LinkOpened += (_, address) => ViewModel.NewTab(address);
        window.Show();
    }

    private void OnKeysChanged(object? sender, EventArgs e) => BuildToolbar();

    /// <summary>Shows what letting go would do.</summary>
    private void ShowGesture(string movement)
    {
        GestureHint.IsOpen = movement.Length > 0;
        if (movement.Length == 0) return;
        GestureArrows.Text = GestureMap.ToArrows(movement);
        GestureName.Text = GestureMap.Find(ViewModel.Context.Settings, movement)?.Title ?? "No command";
    }

    private void ClosePopups()
    {
        AddressBar.ClosePopups();
        ShieldButton.ClosePopup();
        YouTubeShieldButton.ClosePopup();
        AddonBar.ClosePopup();
        DownloadButton.ClosePopup();
        ViewModel.Fill.Close();
    }

    private void OnPageMenuRequested(object? sender, PageContextMenu menu)
    {
        var view = Menus.ForPage(ViewModel, menu);
        if (view.Items.Count == 0) { menu.Complete(null); return; }
        view.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        view.IsOpen = true;
    }

    private void ShowSniffer()
    {
        // A video in full screen gets all of it.
        var isShown = ViewModel.Sniffer.IsOpen && !_isFullScreen;
        if (isShown == (SnifferPanel.Visibility == Visibility.Visible)) return;
        if (!isShown) _snifferHeight = SnifferRow.Height;
        SnifferPanel.Visibility = SnifferSplitter.Visibility = isShown ? Visibility.Visible : Visibility.Collapsed;
        SnifferRow.MinHeight = isShown ? 120 : 0;
        SnifferRow.Height = isShown ? _snifferHeight : new GridLength(0);
    }

    private void ShowSidePanel()
    {
        var isShown = ViewModel.Side.IsOpen && ShowsBars;
        var isRight = ViewModel.Context.Settings.Get(BrowserSettings.SidePanelPosition) == PanelSide.Right;
        var appears = isShown && SidePanel.Visibility != Visibility.Visible;
        if (!appears && isShown == (SidePanel.Visibility == Visibility.Visible) && isRight == _isSideRight) return;
        _isSideRight = isRight;
        SidePanel.Visibility = SideSplitter.Visibility = isShown ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumn(SidePanel, isRight ? 6 : 2);
        Grid.SetColumn(SideSplitter, isRight ? 5 : 3);
        SideSplitter.BorderThickness = isRight ? new Thickness(1, 0, 0, 0) : new Thickness(0, 0, 1, 0);
        var other = isRight ? SideColumn : RightSideColumn;
        (other.MinWidth, other.MaxWidth, other.Width) = (0, double.PositiveInfinity, new GridLength(0));
        (CurrentSideColumn.MinWidth, CurrentSideColumn.MaxWidth) = isShown ? (220, 600) : (0, double.PositiveInfinity);
        CurrentSideColumn.Width = new GridLength(isShown ? ViewModel.Side.Width : 0);
        if (appears) Motion.SlideIn(SidePanel, isRight ? 24 : -24, 0);
    }

    private ColumnDefinition CurrentSideColumn => _isSideRight ? RightSideColumn : SideColumn;

    private void OnSideResized(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e) => ViewModel.Side.KeepWidth(CurrentSideColumn.ActualWidth);

    private void OnTabsResized(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e) =>
        ViewModel.Context.Settings.Set(BrowserSettings.SideTabsWidth, (int)(_tabPosition == TabPosition.Left ? LeftTabsColumn : RightTabsColumn).ActualWidth);

    private void OnSettingChanged(SettingDefinition setting)
    {
        if (setting == BrowserSettings.TabPosition || setting == BrowserSettings.SideTabsWidth || setting == BrowserSettings.ToolbarPosition || setting == BrowserSettings.BookmarkBarPosition) PlaceBars();
        else if (setting == BrowserSettings.Toolbar) BuildToolbar();
        else if (setting == BrowserSettings.SidePanelPosition) ShowSidePanel();
        else if (setting == BrowserSettings.ShowWorkspaces) ShowBars();
    }

    /// <summary>Whether anything but the page itself may be seen.</summary>
    private bool ShowsBars => !_isFullScreen && !ViewModel.IsFocusMode;

    /// <summary>Puts buttons and the address bar into the order the settings ask for.</summary>
    private void BuildToolbar()
    {
        if (AddressBar.IsKeyboardFocusWithin) FocusPage();
        foreach (var panel in Toolbar.Children.OfType<StackPanel>().ToList()) panel.Children.Clear();
        Toolbar.Children.Clear();
        ToolbarParts.Children.Clear();
        var (before, after) = (new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 8, 0) }, new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0) });
        DockPanel.SetDock(after, Dock.Right);
        var current = before;
        foreach (var item in ToolbarItems.Parse(ViewModel.Context.Settings.Get(BrowserSettings.Toolbar)))
        {
            if (item.Id == ToolbarItems.Address) current = after;
            else current.Children.Add(_toolbarParts.FirstOrDefault(p => (string)p.Tag == item.Id) ?? CreateButton(item));
        }
        Toolbar.Children.Add(before);
        Toolbar.Children.Add(after);
        Toolbar.Children.Add(AddressBar);
        // Parts without a place keep working, for example to show a page of an add-on.
        foreach (var part in _toolbarParts.Where(p => p.Parent is null)) ToolbarParts.Children.Add(part);
    }

    private Button CreateButton(ToolbarItem item)
    {
        var keys = ViewModel.Context.Keys.GetText(item.Id);
        var button = new Button { Tag = item.Id, Content = item.Glyph, CommandParameter = item.Id, Command = ViewModel.RunCommand, ToolTip = keys.Length > 0 ? $"{item.Title} ({keys})" : item.Title };
        button.SetResourceReference(StyleProperty, "IconButton");
        System.Windows.Automation.AutomationProperties.SetName(button, item.Title);
        return button;
    }

    private void OnToolbarMenu(object sender, ContextMenuEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        while (source is not null and not FrameworkElement { Tag: string }) source = source is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        e.Handled = true;
        var menu = Menus.ForToolbar(ViewModel, (source as FrameworkElement)?.Tag as string);
        menu.PlacementTarget = Toolbar;
        menu.Placement = e.CursorLeft < 0 ? System.Windows.Controls.Primitives.PlacementMode.Bottom : System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    /// <summary>Puts tabs, toolbar and bookmarks where the settings want them. With the tabs elsewhere the toolbar takes their place in the title bar.</summary>
    private void PlaceBars()
    {
        var settings = ViewModel.Context.Settings;
        var wanted = settings.Get(BrowserSettings.TabPosition);
        var isBottom = settings.Get(BrowserSettings.ToolbarPosition) == EdgePosition.Bottom;
        if (wanted != _tabPosition || isBottom != _isToolbarBottom)
        {
            // Both are without a parent for a moment and would lose what they show.
            TabStrip.DataContext = Toolbar.DataContext = ViewModel;
            foreach (var host in new[] { LeftTabs, RightTabs, BottomTabs }) host.Child = null;
            TitleHost.Children.Clear();
            ToolbarHost.Children.Clear();
            (_tabPosition, _isToolbarBottom) = (wanted, isBottom);
            var isSide = wanted is TabPosition.Left or TabPosition.Right;
            TabStrip.Orientation = isSide ? Orientation.Vertical : Orientation.Horizontal;
            TabStrip.HorizontalAlignment = isSide ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
            TabStrip.VerticalAlignment = isSide ? VerticalAlignment.Top : VerticalAlignment.Center;
            TabStrip.Margin = wanted == TabPosition.Top ? new Thickness(0, 2, 40, 0) : default;
            switch (wanted)
            {
                case TabPosition.Left: LeftTabs.Child = TabStrip; break;
                case TabPosition.Right: RightTabs.Child = TabStrip; break;
                case TabPosition.Bottom: BottomTabs.Child = TabStrip; break;
                default: TitleHost.Children.Add(TabStrip); break;
            }
            var isInTitle = wanted != TabPosition.Top && !isBottom;
            (isInTitle ? TitleHost : ToolbarHost).Children.Add(Toolbar);
            // The free space before the window buttons is what the window can be moved by.
            if (isInTitle) Toolbar.Margin = new Thickness(0, 3, 64, 3);
            else Toolbar.SetResourceReference(MarginProperty, "ToolbarMargin");
            WindowChrome.SetIsHitTestVisibleInChrome(Toolbar, isInTitle);
            Grid.SetRow(ToolbarHost, isBottom ? 7 : 1);
            _popupSide = isBottom ? System.Windows.Controls.Primitives.PlacementMode.Top : System.Windows.Controls.Primitives.PlacementMode.Bottom;
            foreach (var part in _toolbarParts.OfType<IToolbarPart>()) part.OpenTo(_popupSide);
        }
        Grid.SetRow(BookmarkHost, settings.Get(BrowserSettings.BookmarkBarPosition) == EdgePosition.Bottom ? 6 : 2);
        ShowBars();
    }

    /// <summary>While only the page is shown, the address bar still appears for as long as someone types in it.</summary>
    private void ShowToolbar(bool isShown)
    {
        if (!ViewModel.IsFocusMode || _isFullScreen) return;
        ToolbarHost.Visibility = isShown ? Visibility.Visible : Visibility.Collapsed;
        if (TitleHost.Children.Contains(Toolbar)) TitleHost.Visibility = ToolbarHost.Visibility;
    }

    private void ShowBars()
    {
        var isFocused = ViewModel.IsFocusMode && !_isFullScreen;
        TitleBar.Visibility = _isFullScreen ? Visibility.Collapsed : Visibility.Visible;
        TitleHost.Visibility = isFocused ? Visibility.Collapsed : Visibility.Visible;
        WorkspaceHost.Visibility = isFocused || !ViewModel.Context.Settings.Get(BrowserSettings.ShowWorkspaces) ? Visibility.Collapsed : Visibility.Visible;
        LeaveFocusButton.Visibility = isFocused ? Visibility.Visible : Visibility.Collapsed;
        TitleText.Visibility = isFocused || TitleHost.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ToolbarHost.Visibility = BookmarkHost.Visibility = InfoBars.Visibility = ShowsBars ? Visibility.Visible : Visibility.Collapsed;
        ShowTabs();
        ShowSidePanel();
        ShowSniffer();
    }

    private void ShowTabs()
    {
        var width = new GridLength(Math.Clamp(ViewModel.Context.Settings.Get(BrowserSettings.SideTabsWidth), 56, 420));
        foreach (var (position, host, splitter, column) in new[] { (TabPosition.Left, LeftTabs, LeftTabsSplitter, LeftTabsColumn), (TabPosition.Right, RightTabs, RightTabsSplitter, RightTabsColumn) })
        {
            var isShown = _tabPosition == position && ShowsBars;
            host.Visibility = splitter.Visibility = isShown ? Visibility.Visible : Visibility.Collapsed;
            (column.MinWidth, column.MaxWidth, column.Width) = isShown ? (56, 420, width) : (0, double.PositiveInfinity, new GridLength(0));
        }
        BottomTabs.Visibility = _tabPosition == TabPosition.Bottom && ShowsBars ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <returns>The edge of the page that a point on the screen is close to, or null.</returns>
    internal Dock? FindPaneSide(Point screen)
    {
        if (ViewModel.Split is { IsFull: true } || Pages.ActualWidth <= 0 || Pages.ActualHeight <= 0) return null;
        var point = Pages.PointFromScreen(screen);
        var (x, y) = (point.X / Pages.ActualWidth, point.Y / Pages.ActualHeight);
        if (x is < 0 or > 1 || y is < 0 or > 1) return null;
        var nearest = new[] { (Dock.Left, x), (Dock.Right, 1 - x), (Dock.Top, y), (Dock.Bottom, 1 - y) }.MinBy(s => s.Item2);
        return nearest.Item2 < 0.3 ? nearest.Item1 : null;
    }

    private void FocusPage()
    {
        if (ViewModel.ActiveTab is not { } tab || PalettePopup.IsOpen) return;
        if (tab.Content == TabContent.Page && tab.View is { } view) view.Focus();
        else if (tab.Address != TabViewModel.NewTabAddress) Pages.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    private void OnShortcut(object sender, KeyEventArgs e)
    {
        var shortcut = Shortcut.FromEvent(e);
        if (ViewModel.Context.Keys.Listener is { } listener)
        {
            e.Handled = true;
            // Ctrl, Shift and Alt alone are only the beginning.
            if (!shortcut.IsModifier) listener(shortcut);
            return;
        }
        if (FillPopup.TakeKey(shortcut)) { e.Handled = true; return; }
        if (shortcut == new Shortcut(Key.Escape, ModifierKeys.None))
        {
            if (AddressBar.IsKeyboardFocusWithin) return;
            if (ViewModel.Find.IsOpen) ViewModel.Find.Close();
            else if (ViewModel.IsFullScreen) ViewModel.IsFullScreen = false;
            else if (ViewModel.ActiveTab.IsLoading) ViewModel.ActiveTab.View?.StopLoading();
            else return;
            e.Handled = true;
            return;
        }
        if (ViewModel.Context.Keys.Find(shortcut) is not { } command || !command.CanRun(ViewModel)) return;
        e.Handled = true;
        // A page waits for its key event to finish, and a command may close that very page.
        Dispatcher.BeginInvoke(() => { if (ViewModel.Tabs.Count > 0 && command.CanRun(ViewModel)) command.Run(ViewModel); }, DispatcherPriority.Input);
    }

    private void UpdateFrame()
    {
        var isMaximized = WindowState == WindowState.Maximized && !_isFullScreen;
        // Windows lets a maximized window hang over the screen edge by the width of its resize border.
        Root.Margin = isMaximized ? new Thickness(SystemParameters.WindowResizeBorderThickness.Left + SystemParameters.FixedFrameVerticalBorderWidth + 1) : default;
        MaximizeButton.Content = isMaximized ? "\uE923" : "\uE922";
        MaximizeButton.ToolTip = isMaximized ? "Restore" : "Maximize";
        System.Windows.Automation.AutomationProperties.SetName(MaximizeButton, isMaximized ? "Restore" : "Maximize");
    }

    private void UpdateFullScreen()
    {
        var wanted = ViewModel.IsFullScreen || ViewModel.ActiveTab is { IsFullScreen: true };
        if (wanted == _isFullScreen) return;
        var chrome = WindowChrome.GetWindowChrome(this);
        if (wanted)
        {
            _placementBeforeFullScreen = RestoreBounds;
            _stateBeforeFullScreen = WindowState;
            _isFullScreen = true;
            WindowState = WindowState.Normal;
            WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = default, GlassFrameThickness = chrome.GlassFrameThickness });
            ResizeMode = ResizeMode.NoResize;
            NativeWindow.CoverScreen(new WindowInteropHelper(this).EnsureHandle());
        }
        else
        {
            _isFullScreen = false;
            ResizeMode = ResizeMode.CanResize;
            WindowChrome.SetWindowChrome(this, CreateChrome());
            (Left, Top, Width, Height) = (_placementBeforeFullScreen.Left, _placementBeforeFullScreen.Top, _placementBeforeFullScreen.Width, _placementBeforeFullScreen.Height);
            WindowState = _stateBeforeFullScreen;
        }
        UpdateFrame();
        ShowBars();
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnClose(object sender, RoutedEventArgs e) => Close();
    private void OnOpenPopup(object sender, RoutedEventArgs e) => ViewModel.ActiveTab.OpenBlockedPopup();
    private void OnAllowPopups(object sender, RoutedEventArgs e) => ViewModel.ActiveTab.AllowPopups();
    private void OnDismissNotice(object sender, RoutedEventArgs e) => ViewModel.ActiveTab.Notice = "";
    private void OnMenuClick(object sender, RoutedEventArgs e) => OpenBelow(Menus.Main(ViewModel), MenuButton);
    private void OnWorkspaceClick(object sender, RoutedEventArgs e) => OpenBelow(Menus.Workspaces(ViewModel), WorkspaceButton);
    private void OnProfileClick(object sender, RoutedEventArgs e) => OpenBelow(Menus.Profiles(ViewModel), ProfileButton);

    private void OpenBelow(ContextMenu menu, UIElement target)
    {
        menu.PlacementTarget = target;
        menu.Placement = target == WorkspaceButton ? System.Windows.Controls.Primitives.PlacementMode.Bottom : _popupSide;
        // Stays above its own window instead of reaching over whatever is beside it.
        menu.Loaded += (_, _) => menu.HorizontalOffset = Math.Min(0, ActualWidth - 4 - target.TranslatePoint(default, this).X - menu.ActualWidth);
        menu.IsOpen = true;
    }

    private void OnFindKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ViewModel.Find.Next(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        e.Handled = true;
    }
}

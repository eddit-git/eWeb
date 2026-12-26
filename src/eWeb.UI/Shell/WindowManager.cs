using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using eWeb.Core;
using eWeb.UI.Controls;
using Microsoft.Extensions.Logging;

namespace eWeb.UI.Shell;

public sealed class WindowManager(IProfileManager profiles, IProfileContextFactory factory, IDialogs dialogs, ILogger<WindowManager> logger) : IWindowManager
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(1);

    private readonly Dictionary<BrowserWindowViewModel, BrowserWindow> _windows = [];
    private readonly Dictionary<string, Task<ProfileContext>> _contexts = [];
    private readonly Dictionary<ProfileContext, DispatcherTimer> _saves = [];
    private readonly HashSet<string> _deleting = [];
    private readonly DispatcherTimer _rest = new() { Interval = TimeSpan.FromSeconds(30) };
    private Task _closing = Task.CompletedTask;
    private bool _exiting;
    private bool _isWindowsEnding;
    private readonly List<BrowserWindowViewModel> _used = [];

    public IReadOnlyList<BrowserWindowViewModel> Windows => [.. _windows.Keys];
    public IProfileManager Profiles => profiles;
    public IDialogs Dialogs => dialogs;
    public Appearance Appearance { get; } = new();

    /// <summary>The last window closed and everything behind it has stopped.</summary>
    public event EventHandler? AllClosed;

    /// <summary>Opens the startup profile with whatever its settings ask for.</summary>
    /// <param name="address">Opened in addition, when another program asked eWeb to show it.</param>
    /// <param name="restores">Brings the last tabs back whatever the settings say, because eWeb restarted itself.</param>
    public async Task StartAsync(Uri? address, bool restores = false)
    {
        var context = await GetContextAsync(profiles.Current);
        var mode = context.Settings.Get(BrowserSettings.StartupMode);
        var previous = context.Sessions.Previous;
        // After a crash the tabs come back regardless: losing them was not the user's choice.
        if (previous is { Windows.Count: > 0 } && (restores || mode == StartupMode.RestoreSession || context.Sessions.PreviousRunCrashed))
        {
            foreach (var window in previous.Windows) OpenWindow(context, isPrivate: false, window);
            var first = Windows[0];
            if (address is not null) first.NewTab(address);
            if (context.Sessions.PreviousRunCrashed) first.ActiveTab.Notice = "eWeb did not close properly last time. Your tabs are back.";
        }
        else if (address is null && mode == StartupMode.HomePage && AddressParser.Parse(context.Settings.Get(BrowserSettings.HomePage)) is { } home)
            OpenWindow(context, isPrivate: false, address: home);
        else OpenWindow(context, isPrivate: false, address: address);
        if (context.Backups.Restored is { } restored) Windows[0].ActiveTab.Notice = restored ? "Your backup was restored. What was there before is in a new backup on the backup page." : "The backup could not be restored. Nothing was changed.";
        else if (context.IsSafeMode) Windows[0].ActiveTab.Notice = "Safe mode: eWeb runs without experiments, add-ons and graphics card. Restart it to leave safe mode.";
        else if (context.Engine.HasResetFlags) Windows[0].ActiveTab.Notice = "Your experiments were turned off, because eWeb did not stay open the last time it used them.";
        else if (context.Settings.Get(BrowserSettings.RemoteDebugging)) Windows[0].ActiveTab.Notice = "Remote debugging is on. Every program on this PC can control this browser. Turn it off in the settings when you are done.";
        if (context.Updates is { CanUpdate: true } updates && context.Settings.Get(BrowserSettings.CheckUpdates)) _ = LookForUpdateAsync(context, updates);
    }

    private async Task LookForUpdateAsync(ProfileContext context, IUpdateService updates)
    {
        try
        {
            if (await updates.CheckAsync(context.Settings.Get(BrowserSettings.UpdateChannel)) is { } update && _used.LastOrDefault(w => w.Context == context) is { } window)
                window.ActiveTab.Notice = $"eWeb {update.Version} is available. Install it from the page About eWeb.";
        }
        catch (UpdateException ex) { logger.LogInformation(ex, "No update could be looked for"); }
    }

    /// <summary>Opens an address another program passed to eWeb while it was already running.</summary>
    public async Task OpenFromOutsideAsync(Uri? address)
    {
        if (_exiting) return;
        var target = _windows.Keys.LastOrDefault(w => !w.IsPrivate && !w.Context.Profile.IsTemporary);
        if (target is null) { OpenWindow(await GetContextAsync(profiles.Current), isPrivate: false, address: address); return; }
        if (address is not null) target.NewTab(address);
        Activate(target);
    }

    public void OpenWindow(ProfileContext context, bool isPrivate, SavedWindow? state = null, Uri? address = null)
    {
        var (viewModel, window) = Create(context, isPrivate);
        if (state is null)
        {
            viewModel.LoadStored();
            viewModel.NewTab(address);
        }
        else
        {
            viewModel.Restore(state);
            window.RestorePlacement(state);
        }
        window.Show();
        window.Activate();
    }

    public void MoveToNewWindow(TabViewModel tab, Point? screenPosition = null)
    {
        if (tab.Owner is not { } source) return;
        // Created first, so the profile never appears to have run out of windows.
        var (target, window) = Create(tab.Context, tab.IsPrivate);
        source.Release(tab);
        target.Adopt(tab, 0);
        if (screenPosition is { } position)
        {
            var scale = VisualTreeHelper.GetDpi(_windows.GetValueOrDefault(source) ?? window);
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = position.X / scale.DpiScaleX - 120;
            window.Top = position.Y / scale.DpiScaleY - 20;
        }
        window.Show();
        window.Activate();
    }

    public bool IsFrontmost(BrowserWindowViewModel window) => _used.LastOrDefault(w => w.Context == window.Context && w.IsPrivate == window.IsPrivate) == window;

    public void Activate(BrowserWindowViewModel window)
    {
        if (!_windows.TryGetValue(window, out var view)) return;
        if (view.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(view);
        view.Activate();
    }

    public void Close(BrowserWindowViewModel window)
    {
        // Often called by a tab that is still handling its own event.
        if (_windows.TryGetValue(window, out var view)) view.Dispatcher.BeginInvoke(view.Close);
    }

    public async Task OpenProfileAsync(Profile profile)
    {
        if (_windows.Keys.LastOrDefault(w => w.Context.Profile.Id == profile.Id && !w.IsPrivate) is { } open) { Activate(open); return; }
        if (await TryGetContextAsync(profile) is not { } context) return;
        if (context.Sessions.Previous is { Windows.Count: > 0 } previous && context.Settings.Get(BrowserSettings.StartupMode) == StartupMode.RestoreSession && Windows.All(w => w.Context != context))
            foreach (var window in previous.Windows) OpenWindow(context, isPrivate: false, window);
        else OpenWindow(context, isPrivate: false);
    }

    public async Task OpenTemporaryAsync(string name)
    {
        if (await TryGetContextAsync(profiles.CreateTemporary(name)) is { } context) OpenWindow(context, isPrivate: false);
    }

    public async Task DeleteProfileAsync(Profile profile)
    {
        _deleting.Add(profile.Id);
        try
        {
            foreach (var (_, view) in _windows.Where(w => w.Key.Context.Profile.Id == profile.Id).ToList()) view.Close();
            await _closing;
            profiles.Delete(profile);
            if (_windows.Count == 0) OpenWindow(await GetContextAsync(profiles.Current), isPrivate: false);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "A profile folder could not be deleted completely");
            dialogs.Inform("Some files are still in use", "The profile was removed from eWeb, but part of its data could not be deleted. Close any leftover browser processes and delete the folder by hand, or restart Windows first.");
        }
        finally { _deleting.Remove(profile.Id); }
    }

    private void Rest()
    {
        var windows = _windows.Keys.ToList();
        foreach (var window in windows) window.RestTabs(DateTimeOffset.UtcNow);
        if (SystemLoad.MeasureMemory() is { } memory && ResourceCare.RelieveMemory(windows, memory) is not null) logger.LogInformation("A tab was unloaded because memory is short");
        foreach (var context in windows.Select(w => w.Context).Distinct()) _ = context.Resources.MeasureAsync();
    }

    /// <summary>The user wants eWeb back as soon as it has closed.</summary>
    public bool IsRestarting { get; private set; }

    public bool IsSafeRestart { get; private set; }

    public async Task RestartAsync(bool inSafeMode = false)
    {
        IsSafeRestart = inSafeMode;
        IsRestarting = true;
        await ExitAsync();
        // The user may have chosen to wait for a download.
        if (!_exiting) IsRestarting = false;
    }

    public async Task ExitAsync()
    {
        if (_exiting || !_windows.Keys.Select(w => w.Context).Distinct().All(c => ConfirmDownloads(c.Downloads.Items.Count(i => i.IsActive)))) return;
        _exiting = true;
        foreach (var context in _windows.Keys.Select(w => w.Context).Distinct().ToList())
        {
            await SaveSessionAsync(context);
            await StoreWorkspacesAsync(context, CaptureSession(context));
        }
        foreach (var view in _windows.Values.ToList()) view.Close();
    }

    /// <summary>Stores the open tabs while Windows is shutting down, when there is no time to close properly.</summary>
    public void SaveEverythingNow()
    {
        _isWindowsEnding = true;
        var contexts = _windows.Keys.Select(w => w.Context).Where(c => !c.Profile.IsTemporary).Distinct().Select(c => (Context: c, State: CaptureSession(c))).ToList();
        Task.Run(async () =>
        {
            foreach (var (context, state) in contexts)
            {
                if (state.Windows.Count > 0) await context.Sessions.SaveCurrentAsync(state);
                await StoreWorkspacesAsync(context, state);
                await context.Sessions.EndAsync();
            }
        }).Wait(TimeSpan.FromSeconds(3));
    }

    public void RequestSessionSave(ProfileContext context)
    {
        if (_exiting || context.Profile.IsTemporary) return;
        if (!_saves.TryGetValue(context, out var timer))
        {
            _saves[context] = timer = new DispatcherTimer { Interval = SaveDelay };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                _ = SaveSessionAsync(context);
            };
        }
        timer.Stop();
        timer.Start();
    }

    public SessionState CaptureSession(ProfileContext context) =>
        new([.. _windows.Keys.Where(w => w.Context == context && !w.IsPrivate && w.Tabs.Count > 0).Select(w => w.ToState())]);

    private (BrowserWindowViewModel, BrowserWindow) Create(ProfileContext context, bool isPrivate)
    {
        var viewModel = new BrowserWindowViewModel(context, this, isPrivate);
        var window = new BrowserWindow(viewModel) { WindowStartupLocation = WindowStartupLocation.CenterScreen };
        if (_windows.Values.LastOrDefault(w => w.WindowState == WindowState.Normal && w.IsVisible) is { } last)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            (window.Left, window.Top, window.Width, window.Height) = (last.Left + 28, last.Top + 28, last.Width, last.Height);
        }
        _windows[viewModel] = window;
        if (!_rest.IsEnabled)
        {
            _rest.Tick += (_, _) => Rest();
            _rest.Start();
        }
        _used.Add(viewModel);
        window.Activated += (_, _) => { Appearance.Follow(context); _used.Remove(viewModel); _used.Add(viewModel); };
        window.Closing += OnClosing;
        window.Closed += OnClosed;
        return (viewModel, window);
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        var window = ((BrowserWindow)sender!).ViewModel;
        if (_exiting || _isWindowsEnding) return;
        if (PageCloseGuard.IsHostCloseSuppressed) { e.Cancel = true; return; }
        var isLast = !_windows.Keys.Any(w => w != window && w.Context == window.Context && (w.IsPrivate || !window.IsPrivate || _windows.Count == 1));
        if (isLast && !ConfirmDownloads(window.Context.Downloads.Items.Count(i => i.IsActive && (i.IsPrivate || !window.IsPrivate)))) { e.Cancel = true; return; }
        if (window.Tabs.Count < 2 || _deleting.Contains(window.Context.Profile.Id) || !window.Context.Settings.Get(BrowserSettings.ConfirmCloseWindow)) return;
        e.Cancel = !dialogs.Confirm($"Close {window.Tabs.Count} tabs?", "You can turn this question off in Settings, General.", "Close window");
    }

    private bool ConfirmDownloads(int count) =>
        count == 0 || dialogs.Confirm(count == 1 ? "A download is not finished" : $"{count} downloads are not finished", "Closing now stops them.", "Close and stop", isDangerous: true);

    private void OnClosed(object? sender, EventArgs e)
    {
        var view = (BrowserWindow)sender!;
        var window = view.ViewModel;
        var context = window.Context;
        // The last window is what the next start restores, so its tabs are captured before they go.
        var state = CaptureSession(context);
        if (!_exiting && !window.IsPrivate && window.Tabs.Count > 0)
            context.RecentlyClosed.Add(new ClosedItem(window.ActiveTab.ToState(), 0, window.ToState()));
        var own = window.IsPrivate || window.Tabs.Count == 0 ? null : new SessionState([window.ToState()]);
        _windows.Remove(window);
        _used.Remove(window);
        var stored = _exiting || own is null ? Task.CompletedTask : StoreWorkspacesAsync(context, own);
        window.Dispose();
        if (window.IsPrivate && !_windows.Keys.Any(w => w.Context == context && w.IsPrivate)) { context.Permissions.ForgetPrivate(); context.Downloads.ForgetPrivate(); }

        if (_windows.Keys.Any(w => w.Context == context))
        {
            if (_windows.Keys.Any(w => w.Context == context && !w.IsPrivate)) RequestSessionSave(context);
            else _ = SaveSessionAsync(context, state);
            return;
        }
        _closing = CloseContextAsync(_closing, stored, context, _exiting ? null : state);
    }

    private async Task CloseContextAsync(Task previous, Task stored, ProfileContext context, SessionState? state)
    {
        await previous;
        if (_saves.Remove(context, out var timer)) timer.Stop();
        try
        {
            await stored;
            if (state is not null) await SaveSessionAsync(context, state);
            await factory.CloseAsync(context);
        }
        catch (Exception ex) { logger.LogError(ex, "A profile did not close cleanly"); }
        _contexts.Remove(context.Profile.Id);
        if (_windows.Count == 0 && _contexts.Count == 0 && _deleting.Count == 0) AllClosed?.Invoke(this, EventArgs.Empty);
    }

    private Task SaveSessionAsync(ProfileContext context) => SaveSessionAsync(context, CaptureSession(context));

    private async Task SaveSessionAsync(ProfileContext context, SessionState state)
    {
        if (context.Profile.IsTemporary || state.Windows.Count == 0 || _deleting.Contains(context.Profile.Id)) return;
        try { await context.Sessions.SaveCurrentAsync(state); }
        catch (Exception ex) { logger.LogError(ex, "The session could not be saved"); }
    }

    /// <summary>Keeps the tabs of workspaces that no open window has any more. Someone with a single workspace expects closed windows to stay closed.</summary>
    private async Task StoreWorkspacesAsync(ProfileContext context, SessionState state)
    {
        if (context.Workspaces.All.Count < 2 || _deleting.Contains(context.Profile.Id)) return;
        foreach (var (id, tabs) in state.ByWorkspace().Where(w => _exiting || _isWindowsEnding || !_windows.Keys.Any(o => o.Context == context && o.Holds(w.Key))).ToList())
        {
            try { await context.Workspaces.StoreAsync(id, tabs); }
            catch (Exception ex) { logger.LogError(ex, "The tabs of a workspace could not be stored"); }
        }
    }

    private async Task<ProfileContext?> TryGetContextAsync(Profile profile)
    {
        try { return await GetContextAsync(profile); }
        catch (Exception ex)
        {
            logger.LogError(ex, "A profile could not be opened");
            dialogs.Inform("This profile could not be opened", ex.Message);
            return null;
        }
    }

    private async Task<ProfileContext> GetContextAsync(Profile profile)
    {
        // The same folder cannot be used again until the previous engine has let go of it.
        while (!_closing.IsCompleted) await _closing;
        if (_contexts.TryGetValue(profile.Id, out var running)) return await running;
        var opening = _contexts[profile.Id] = factory.OpenAsync(profile);
        try
        {
            var context = await opening;
            // The first window should not appear in one look and change to another.
            Appearance.Follow(context);
            context.Engine.Advised += (_, advice) =>
            {
                if (_used.LastOrDefault(w => w.Context == context) is { } window) window.ActiveTab.Notice = advice == EngineAdvice.UpdateReady
                    ? "A newer Chromium with security fixes is installed. Restart eWeb to use it."
                    : "The graphics card part of Chromium has ended several times. If pages flicker or stay black, restart in safe mode from the experiments page, or turn off hardware acceleration.";
            };
            context.Downloads.ChoosePath = item => dialogs.SaveFile("Save as", item.Path, "All files|*.*");
            // Applies to the whole program, so one profile without the graphics card is enough.
            if (!context.Settings.Get(BrowserSettings.HardwareAcceleration)) System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            return context;
        }
        catch
        {
            _contexts.Remove(profile.Id);
            throw;
        }
    }
}

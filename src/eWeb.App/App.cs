using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using eWeb.Core;
using eWeb.UI.Shell;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace eWeb.App;

internal sealed class App : Application
{
    private readonly IServiceProvider _services;
    private readonly SingleInstance _instance;
    private readonly ILogger _logger;
    private readonly string? _address;
    private WindowManager? _windows;
    private readonly bool _restores;

    public bool IsSafeRestart => _triesSafeMode || _windows is { IsSafeRestart: true };
    public bool IsRestarting => _triesSafeMode || _windows is { IsRestarting: true };
    private bool _triesSafeMode;

    public App(IServiceProvider services, SingleInstance instance, ILogger logger, string? address, bool restores)
    {
        _restores = restores;
        _services = services;
        _instance = instance;
        _logger = logger;
        _address = address;
        // Chromium must finish closing before the process ends, so shutdown is explicit.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        DispatcherUnhandledException += OnUnhandledException;
        eWeb.Theming.Styles.Load(this);
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            _windows = _services.GetRequiredService<WindowManager>();
            _windows.AllClosed += (_, _) => Shutdown(0);
            await _windows.StartAsync(AddressParser.Parse(_address), _restores);
            _ = _instance.ListenAsync(text => Dispatcher.BeginInvoke(() => _ = _windows.OpenFromOutsideAsync(AddressParser.Parse(text))));
        }
        catch (Exception ex)
        {
            _logger.Fatal(ex, "Startup failed");
            OfferHelp(ex);
            Shutdown(1);
        }
    }

    private void OfferHelp(Exception ex)
    {
        var dialogs = _services.GetRequiredService<IDialogs>();
        if (ex is EngineStartException { IsMissing: true })
        {
            if (!dialogs.Confirm("eWeb needs the WebView2 Runtime", ex.Message + " Microsoft offers it for free.", "Open the download page")) return;
            using var page = Process.Start(new ProcessStartInfo("https://developer.microsoft.com/microsoft-edge/webview2/") { UseShellExecute = true });
        }
        else if (!_services.GetRequiredService<StartOptions>().IsSafeMode)
            _triesSafeMode = dialogs.Confirm("eWeb could not start", (ex is EngineStartException ? ex.Message : "Details were saved to the log.") + "\n\nSafe mode starts without experiments, add-ons and the graphics card.", "Try safe mode");
        else dialogs.Inform("eWeb could not start", ex is EngineStartException ? ex.Message : "Details were saved to the log.");
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        _windows?.SaveEverythingNow();
    }

    // State is unknown after an unexpected error, so eWeb reports it and closes rather than carrying on.
    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _logger.Fatal(e.Exception, "Unhandled UI exception");
        e.Handled = true;
        MessageBox.Show("eWeb ran into an unexpected problem and has to close. Details were saved to the log. Your tabs will be back at the next start.",
            "eWeb", MessageBoxButton.OK, MessageBoxImage.Error);
        Shutdown(1);
    }
}

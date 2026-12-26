using System.Globalization;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.UI.Shell;

namespace eWeb.UI.Pages;

public sealed partial class AboutViewModel(TabViewModel tab) : ObservableObject
{
    public static string AppVersion { get; } = typeof(AboutViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "unknown";

    public string Engine => tab.Context.Engine.Info is { } info ? $"{info.Name}, Chromium {info.ChromiumVersion}" : "Not running";
    public string Runtime => global::System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription;
    public string System => Environment.OSVersion.VersionString;
    public string ProfileName => tab.Context.Profile.Name;

    [ObservableProperty] public partial string Sandbox { get; private set; } = "Not measured yet";

    public bool IsUpdateReady => tab.Context.Engine.IsUpdateReady;

    // ---- Versions of eWeb ----

    public bool CanUpdate => tab.Context.Updates is { CanUpdate: true };

    [ObservableProperty] public partial string UpdateMessage { get; private set; } = tab.Context.Updates?.Obstacle is { Length: > 0 } obstacle ? obstacle : "Not checked yet";

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))] public partial UpdateManifest? Update { get; private set; }

    [RelayCommand]
    private async Task CheckUpdate()
    {
        UpdateMessage = "Checking…";
        try
        {
            Update = await tab.Context.Updates!.CheckAsync(tab.Context.Settings.Get(BrowserSettings.UpdateChannel));
            UpdateMessage = Update is null ? "This is the newest version." : $"Version {Update.Version} is available, {Update.Size / 1_000_000.0:N0} MB. {Update.Notes}";
        }
        catch (UpdateException ex) { UpdateMessage = ex.Message; }
    }

    private bool CanInstallUpdate => Update is not null;

    /// <summary>Loads the version, then closes eWeb for the installer, which opens it again with the same tabs.</summary>
    [RelayCommand(CanExecute = nameof(CanInstallUpdate))]
    private async Task InstallUpdate()
    {
        try
        {
            await tab.Context.Updates!.DownloadAsync(Update!, new Progress<double>(done => UpdateMessage = $"Loading… {done:P0}"));
            UpdateMessage = "Restarting eWeb to install the update.";
            await Restart();
        }
        catch (UpdateException ex) { UpdateMessage = ex.Message; }
    }

    /// <summary>True when eWeb can register itself with Windows (always true when running from an executable).</summary>
    public bool CanBeDefault { get; } = !string.IsNullOrWhiteSpace(Environment.ProcessPath);

    [ObservableProperty] public partial bool IsDefaultBrowser { get; private set; } = DefaultBrowser.IsDefault();

    public string DefaultBrowserMessage => IsDefaultBrowser
        ? "eWeb is your default browser in Windows."
        : "Opens links and web files from other programs in eWeb. Registers eWeb with Windows and opens Default Apps settings.";

    [RelayCommand]
    private void ChooseDefault()
    {
        DefaultBrowser.OpenWindowsSettings();
        IsDefaultBrowser = DefaultBrowser.IsDefault();
        OnPropertyChanged(nameof(DefaultBrowserMessage));
    }

    [ObservableProperty] public partial string ReportMessage { get; private set; } = "";

    [RelayCommand] private Task Restart() => tab.Owner?.Shell.RestartAsync() ?? Task.CompletedTask;

    [RelayCommand]
    private async Task SaveReport()
    {
        if (tab.Owner?.Shell.Dialogs.SaveFile("Save a diagnostic report", $"eWeb report {DateTime.Now:yyyy-MM-dd}.zip", "ZIP files|*.zip") is not { } path) return;
        try
        {
            await tab.Context.Diagnostics.SaveReportAsync(path, await Task.Run(Summarize));
            ReportMessage = "The report is saved. Look through it before you give it to anyone.";
            ShellFiles.Reveal(path);
        }
        catch (Exception ex) when (ex is global::System.IO.IOException or UnauthorizedAccessException) { ReportMessage = "The report could not be saved. " + ex.Message; }
    }

    /// <summary>Names of settings, never their values: those can hold addresses and folders.</summary>
    internal string Summarize()
    {
        var context = tab.Context;
        var memory = new SystemLoad().Measure();
        var processes = context.Diagnostics.GetEngineProcesses();
        return string.Join(Environment.NewLine,
        [
            $"eWeb {AppVersion}", $"Engine: {Engine}", $"Runtime: {Runtime}", $"Windows: {System}, language {CultureInfo.CurrentUICulture.Name}",
            $"Processors: {Environment.ProcessorCount}, memory: {memory?.TotalMemory / (1024 * 1024):N0} MB", $"Safe mode: {context.IsSafeMode}, newer engine waiting: {IsUpdateReady}",
            $"Experiments: {(context.Engine.ActiveFlags.Count == 0 ? "none" : EngineFlag.Write(context.Engine.ActiveFlags))}",
            $"Add-ons: {context.Addons.Installed.Count}, of them on: {context.Addons.Installed.Count(a => a.IsEnabled)}",
            $"Changed settings: {string.Join(", ", BrowserSettings.All.Where(context.Settings.IsModified).Select(s => s.Key))}",
            "Engine processes:", .. processes.Select(p => $"  {p.Type}, integrity {(p.IntegrityLevel is { } level ? $"0x{level:X}" : "unknown")}"),
        ]);
    }

    /// <summary>Looks at the running processes rather than reporting what the configuration asks for.</summary>
    [RelayCommand]
    private async Task MeasureSandbox() => Sandbox = await Task.Run(tab.Context.Diagnostics.GetRendererSandboxStatus) switch
    {
        SandboxStatus.Active => "Active: every page process runs with reduced rights",
        SandboxStatus.Inactive => "Not active: a page process runs with normal user rights",
        _ => "Unknown: no page process is running, or it could not be inspected",
    };
}

public sealed record UnknownPageViewModel(Uri Address)
{
    public string Text => Address.AbsoluteUri;
}

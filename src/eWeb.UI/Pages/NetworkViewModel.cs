using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.UI.Shell;

namespace eWeb.UI.Pages;

public sealed record PresetCard(NetworkPreset Preset, bool IsUsed);

public sealed record DnsRow(DnsProvider Provider, bool IsUsed);

public sealed record StepRow(ConnectionStep Step)
{
    public string Time => Step.Duration is { } duration ? $"{duration.TotalMilliseconds:N0} ms" : "";
}

/// <param name="Share">From 0 to 1, compared with the largest.</param>
public sealed record UsageRow(string Host, string Text, double Share);

/// <summary>eweb://network: presets, a connection test, what was received, and Chromium's own log.</summary>
public sealed partial class NetworkViewModel : ObservableObject, IDisposable
{
    private readonly TabViewModel _tab;
    private readonly ISettingsService _settings;
    private readonly IWindowManager _shell;
    private CancellationTokenSource? _test;

    public NetworkViewModel(TabViewModel tab)
    {
        _tab = tab;
        _settings = tab.Context.Settings;
        _shell = tab.Owner?.Shell ?? throw new InvalidOperationException("The network page needs a window.");
        _settings.Changed += OnSettingChanged;
        tab.PropertyChanged += OnTabChanged;
        Refresh();
    }

    [ObservableProperty] public partial IReadOnlyList<PresetCard> Presets { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<DnsRow> Servers { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<SettingItem> Items { get; private set; } = [];
    [ObservableProperty] public partial bool NeedsRestart { get; private set; }

    [ObservableProperty] public partial string Address { get; set; } = "example.com";
    [ObservableProperty] public partial string Error { get; private set; } = "";
    [ObservableProperty] public partial bool IsTesting { get; private set; }
    public ObservableCollection<StepRow> Steps { get; } = [];

    [ObservableProperty] public partial IReadOnlyList<UsageRow> Usage { get; private set; } = [];
    [ObservableProperty] public partial string UsageText { get; private set; } = "";
    [ObservableProperty] public partial string LogText { get; private set; } = "";
    [ObservableProperty] public partial bool HasLog { get; private set; }

    public bool LogsNextStart => _settings.Get(BrowserSettings.LogNextStart);

    public void Dispose()
    {
        _test?.Cancel();
        _settings.Changed -= OnSettingChanged;
        _tab.PropertyChanged -= OnTabChanged;
    }

    [RelayCommand]
    private void UsePreset(PresetCard card)
    {
        if (card.IsUsed) return;
        var changes = NetworkPreset.Scope.Where(s => !_settings.GetValue(s).Equals(card.Preset.GetValue(s))).Select(s => $"{s.Title}: {Describe(s, card.Preset.GetValue(s))}");
        if (_shell.Dialogs.Confirm($"Use {card.Preset.Name}?", "This changes:\n\n" + string.Join("\n", changes), "Use it")) card.Preset.Apply(_settings);
    }

    [RelayCommand]
    private void UseServer(DnsRow row)
    {
        _settings.Set(BrowserSettings.SecureDnsServer, row.Provider.Address);
        if (_settings.Get(BrowserSettings.SecureDns) is not (SecureDnsMode.Prefer or SecureDnsMode.Only)) _settings.Set(BrowserSettings.SecureDns, SecureDnsMode.Prefer);
    }

    [RelayCommand] private Task Restart() => _shell.RestartAsync();

    [RelayCommand]
    private async Task Test()
    {
        Error = "";
        if (AddressParser.Parse(Address) is not { Scheme: "http" or "https" } address) { Error = "Enter a site such as example.com."; return; }
        _test?.Cancel();
        var test = _test = new CancellationTokenSource();
        Steps.Clear();
        IsTesting = true;
        try { await _tab.Context.Connections.TestAsync(address, step => { if (test == _test) Steps.Add(new StepRow(step)); }, test.Token); }
        catch (OperationCanceledException) { }
        finally { if (test == _test) IsTesting = false; }
    }

    [RelayCommand]
    private void ToggleLog() => _settings.Set(BrowserSettings.LogNextStart, !LogsNextStart);

    [RelayCommand]
    private async Task SaveLog()
    {
        if (_shell.Dialogs.SaveFile("Save the network log", "eweb-network-log.json", "JSON files|*.json") is not { } path) return;
        try
        {
            // Chromium may still be writing to it.
            await using var source = new FileStream(_tab.Context.Folder.NetworkLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            await using var target = File.Create(path);
            await source.CopyToAsync(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _shell.Dialogs.Inform("The log could not be saved", ex.Message); }
    }

    [RelayCommand]
    private void DeleteLog()
    {
        try { File.Delete(_tab.Context.Folder.NetworkLog); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _shell.Dialogs.Inform("The log is still being written", "Restart eWeb first. Then it can be deleted."); }
        Refresh();
    }

    /// <summary>Certificates belong to Windows, and so does the program that manages them.</summary>
    [RelayCommand]
    private void OpenCertificates()
    {
        try { using var program = Process.Start(new ProcessStartInfo("certmgr.msc") { UseShellExecute = true }); }
        catch (Win32Exception ex) { _shell.Dialogs.Inform("Windows could not open its certificates", ex.Message); }
    }

    private static string Describe(SettingDefinition setting, object value) => setting.Choices.FirstOrDefault(c => c.Value.Equals(value))?.Label ?? (value is bool isOn ? isOn ? "on" : "off" : value.ToString()!);

    private void OnSettingChanged(SettingDefinition setting)
    {
        if (setting.Category == BrowserSettings.Network || setting == BrowserSettings.LocalAddresses) Refresh();
    }

    private void OnTabChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TabViewModel.IsShown) && _tab.IsShown) Refresh();
    }

    private void Refresh()
    {
        Presets = [.. NetworkPreset.All.Select(p => new PresetCard(p, p.IsApplied(_settings)))];
        var usesServer = _settings.Get(BrowserSettings.SecureDns) is SecureDnsMode.Prefer or SecureDnsMode.Only;
        Servers = [.. SecureDns.Providers.Select(p => new DnsRow(p, usesServer && _settings.Get(BrowserSettings.SecureDnsServer) == p.Address))];
        if (Items.Count == 0) Items = [.. BrowserSettings.All.Where(s => s.Category == BrowserSettings.Network && !s.IsStructured).Select(s => new SettingItem(s, _tab.Context, _shell.Dialogs))];
        else foreach (var item in Items) item.Refresh();
        NeedsRestart = _tab.Context.NeedsRestart;
        OnPropertyChanged(nameof(LogsNextStart));

        var usage = _tab.Context.Engine.Usage;
        var largest = usage.GetLargest(10);
        Usage = [.. largest.Select(h => new UsageRow(h.Host, $"{SiteDataRow.FormatSize(h.Bytes)} in {h.Requests:N0} {(h.Requests == 1 ? "request" : "requests")}", largest[0].Bytes > 0 ? (double)h.Bytes / largest[0].Bytes : 0))];
        UsageText = usage.Requests == 0 ? "Nothing yet. This counts requests of pages while the network sniffer may record them."
            : $"{SiteDataRow.FormatSize(usage.Bytes)} in {usage.Requests:N0} requests since eWeb started, without private windows. Files from the cache count as nothing.";
        var log = new FileInfo(_tab.Context.Folder.NetworkLog);
        HasLog = log.Exists;
        LogText = LogsNextStart ? "Chromium writes the log after the next start, until eWeb closes."
            : log.Exists ? $"Recorded on {log.LastWriteTime:yyyy-MM-dd HH:mm}. It names every site that was opened, also in private windows. Cookies and passwords are left out."
            : "For finding faults that nothing else explains. The file names every site that is opened, also in private windows.";
    }
}
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.UI.Shell;

namespace eWeb.UI.Pages;

public sealed partial class FlagRow(EngineFlag flag, Action<FlagRow> change) : ObservableObject
{
    private bool _isShowing;

    public EngineFlag Flag { get; } = flag;
    public string Risk => Flag.Risk switch { FlagRisk.High => "High risk", FlagRisk.Medium => "Medium risk", _ => "Low risk" };

    [ObservableProperty] public partial bool IsOn { get; set; }
    [ObservableProperty] public partial string State { get; private set; } = "";

    internal void Show(bool isOn, bool isActive)
    {
        _isShowing = true;
        IsOn = isOn;
        _isShowing = false;
        State = (isActive ? "Running now" : "Off now, as by default") + (isOn == isActive ? "" : isOn ? ", on after a restart" : ", off after a restart");
    }

    partial void OnIsOnChanged(bool value) { if (!_isShowing) change(this); }
}

public sealed record FlagGroup(string Name, IReadOnlyList<FlagRow> Rows);

/// <summary>eweb://flags: experimental parts of Chromium.</summary>
public sealed partial class ExperimentsViewModel : ObservableObject, IDisposable
{
    private readonly TabViewModel _tab;
    private readonly ISettingsService _settings;
    private readonly IReadOnlyList<FlagRow> _rows;

    public ExperimentsViewModel(TabViewModel tab)
    {
        (_tab, _settings) = (tab, tab.Context.Settings);
        _rows = [.. EngineFlag.All.Select(f => new FlagRow(f, Change))];
        _settings.Changed += OnSettingChanged;
        Refresh();
        OnQueryChanged("");
    }

    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<FlagGroup> Groups { get; private set; } = [];
    [ObservableProperty] public partial bool NeedsRestart { get; private set; }
    [ObservableProperty] public partial bool HasAny { get; private set; }

    public string EngineText => _tab.Context.Engine.Info is not { } info ? "The browser engine is not running."
        : int.TryParse(info.ChromiumVersion.Split('.')[0], out var version) && version == EngineFlag.CheckedVersion ? $"All of these were checked with Chromium {version}, the version that is running."
        : $"These were checked with Chromium {EngineFlag.CheckedVersion}. Version {info.ChromiumVersion} is running, where some may have no effect.";

    public bool IsSafeMode => _tab.Context.IsSafeMode;

    public void Dispose() => _settings.Changed -= OnSettingChanged;

    [RelayCommand]
    private void ResetAll() => _settings.Reset(BrowserSettings.EngineFlags);

    [RelayCommand] private Task Restart() => _tab.Owner?.Shell.RestartAsync() ?? Task.CompletedTask;

    [RelayCommand]
    private Task RestartSafely() => _tab.Owner is { Shell: { } shell } && shell.Dialogs.Confirm("Restart in safe mode?", "eWeb starts again with your tabs, but without add-ons and without the graphics card, until you close it. Your experiments are turned off for good.", "Restart")
        ? shell.RestartAsync(inSafeMode: true) : Task.CompletedTask;

    partial void OnQueryChanged(string value)
    {
        var text = value.Trim();
        Groups = [.. _rows.Where(r => text.Length == 0 || $"{r.Flag.Name} {r.Flag.Description} {r.Flag.Category} {r.Flag.Switch}".Contains(text, StringComparison.CurrentCultureIgnoreCase)).GroupBy(r => r.Flag.Category).Select(g => new FlagGroup(g.Key, [.. g]))];
    }

    private void Change(FlagRow row)
    {
        if (row.IsOn && row.Flag.Risk == FlagRisk.High && _tab.Owner?.Shell.Dialogs.Confirm($"Turn on {row.Flag.Name}?", row.Flag.Description + "\n\nIf eWeb closes within a minute after it was started with experiments, it turns all of them off at the next start.", "Turn on", isDangerous: true) != true)
        {
            Refresh();
            return;
        }
        _settings.Set(BrowserSettings.EngineFlags, EngineFlag.Write(_rows.Where(r => r.IsOn).Select(r => r.Flag)));
        Refresh();
    }

    private void OnSettingChanged(SettingDefinition setting) { if (setting == BrowserSettings.EngineFlags) Refresh(); }

    private void Refresh()
    {
        var (wanted, active) = (EngineFlag.Read(_settings.Get(BrowserSettings.EngineFlags)), _tab.Context.Engine.ActiveFlags);
        foreach (var row in _rows) row.Show(wanted.Contains(row.Flag), active.Contains(row.Flag));
        HasAny = wanted.Count > 0;
        NeedsRestart = !wanted.SequenceEqual(active);
    }
}
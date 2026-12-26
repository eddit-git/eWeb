using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.UI.Controls;
using eWeb.UI.Shell;

namespace eWeb.UI.Pages;

/// <summary>One key combination of one command.</summary>
public sealed record KeyChip(CommandKeys Owner, Shortcut Shortcut)
{
    public string Text => Shortcut.ToString();
}

/// <summary>A command with the keys that run it.</summary>
public sealed partial class CommandKeys(BrowserCommand command) : ObservableObject
{
    public BrowserCommand Command { get; } = command;

    [ObservableProperty] public partial IReadOnlyList<KeyChip> Keys { get; private set; } = [];
    [ObservableProperty] public partial bool IsChanged { get; private set; }

    /// <summary>The next combination belongs to this command.</summary>
    [ObservableProperty] public partial bool IsListening { get; internal set; }

    internal void Update(KeyMap map)
    {
        Keys = [.. map.Get(Command.Id).Select(s => new KeyChip(this, s))];
        IsChanged = map.IsChanged(Command.Id);
    }
}

/// <summary>A movement of the mouse and the command it runs.</summary>
public sealed class GestureRow(ISettingsService settings, string movement, IReadOnlyList<SettingChoice> commands) : ObservableObject
{
    public string Arrows { get; } = GestureMap.ToArrows(movement);
    public IReadOnlyList<SettingChoice> Commands { get; } = commands;

    public string CommandId
    {
        get => GestureMap.GetId(settings, movement);
        set
        {
            if (value is null || value == CommandId) return;
            GestureMap.Set(settings, movement, value);
            OnPropertyChanged();
        }
    }
}

public sealed partial class ShortcutsViewModel : ObservableObject, IDisposable
{
    private readonly IDialogs _dialogs;
    private readonly KeyMap _keys;
    private readonly IReadOnlyList<CommandKeys> _all;

    public ShortcutsViewModel(TabViewModel tab)
    {
        _dialogs = tab.Owner?.Shell.Dialogs ?? throw new InvalidOperationException("The page for shortcuts needs a window.");
        _keys = tab.Context.Keys;
        var settings = tab.Context.Settings;
        _all = [.. BrowserCommands.All.Select(c => new CommandKeys(c))];
        Mouse = [.. new SettingDefinition[] { BrowserSettings.UseGestures, BrowserSettings.UseRocker, BrowserSettings.TabMiddleClick, BrowserSettings.TabWheel }.Select(s => new SettingItem(s, tab.Context, _dialogs))];
        IReadOnlyList<SettingChoice> commands = [new("", "Nothing"), .. BrowserCommands.All.Where(c => c.IsListed).OrderBy(c => c.Title, StringComparer.CurrentCulture).Select(c => new SettingChoice(c.Id, c.Title))];
        Gestures = [.. GestureMap.Defaults.Keys.Select(m => new GestureRow(settings, m, commands))];
        _keys.Changed += OnKeysChanged;
        Update();
        Search();
    }

    public IReadOnlyList<SettingItem> Mouse { get; }
    public IReadOnlyList<GestureRow> Gestures { get; }

    [ObservableProperty] public partial IReadOnlyList<CommandKeys> Rows { get; private set; } = [];

    /// <summary>Words of the title, or a combination such as Ctrl+T.</summary>
    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial string Error { get; private set; } = "";
    [ObservableProperty] public partial bool HasChanges { get; private set; }

    public void Dispose()
    {
        StopListening();
        _keys.Changed -= OnKeysChanged;
    }

    /// <summary>Also called when the page loses the keyboard, so that no key gets lost later.</summary>
    public void StopListening()
    {
        foreach (var row in _all) row.IsListening = false;
        _keys.Listener = null;
    }

    partial void OnQueryChanged(string value) => Search();

    [RelayCommand]
    private void Listen(CommandKeys row)
    {
        StopListening();
        Error = "";
        row.IsListening = true;
        _keys.Listener = shortcut => OnKeys(row, shortcut);
    }

    [RelayCommand] private void Remove(KeyChip chip) => _keys.Remove(chip.Owner.Command.Id, chip.Shortcut);
    [RelayCommand] private void Reset(CommandKeys row) => _keys.Reset(row.Command.Id);

    [RelayCommand]
    private void ResetAll()
    {
        if (_dialogs.Confirm("Reset all shortcuts?", "Every command gets its original keys back.", "Reset all")) _keys.ResetAll();
    }

    private void OnKeys(CommandKeys row, Shortcut shortcut)
    {
        StopListening();
        if (shortcut == new Shortcut(System.Windows.Input.Key.Escape, System.Windows.Input.ModifierKeys.None)) return;
        if (KeyMap.GetProblem(shortcut) is { } problem) { Error = $"{shortcut}: {problem}"; return; }
        if (_keys.Find(shortcut) is { } other)
        {
            if (other.Id == row.Command.Id) return;
            if (!_dialogs.Confirm("These keys are in use", $"{shortcut} belongs to “{other.Title}”. Should it run “{row.Command.Title}” instead?", "Use it here")) return;
        }
        _keys.Add(row.Command.Id, shortcut);
    }

    private void OnKeysChanged(object? sender, EventArgs e)
    {
        Update();
        Search();
    }

    private void Update()
    {
        foreach (var row in _all) row.Update(_keys);
        HasChanges = _all.Any(r => r.IsChanged);
    }

    private void Search()
    {
        var query = Query.Trim();
        // Numbered commands only appear when somebody looks for them.
        Rows = [.. _all.Where(r => query.Length == 0 ? r.Command.IsListed || r.IsChanged : PaletteViewModel.Matches(r.Command.Title, query) || r.Keys.Any(k => k.Text.Contains(query, StringComparison.OrdinalIgnoreCase)))];
    }
}
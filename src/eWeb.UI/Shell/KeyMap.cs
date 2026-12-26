using System.Text.Json;
using System.Windows.Input;
using eWeb.Core;

namespace eWeb.UI.Shell;

/// <summary>Which keys run which command in one profile: the defaults, with what the user changed.</summary>
public sealed class KeyMap
{
    private static readonly HashSet<Shortcut> OfText = [.. new[] { "Ctrl+C", "Ctrl+X", "Ctrl+V", "Ctrl+A", "Ctrl+Z", "Ctrl+Y" }.Select(Shortcut.Parse)];

    private readonly ISettingsService _settings;
    private Dictionary<string, IReadOnlyList<Shortcut>> _own = [];
    private Dictionary<Shortcut, BrowserCommand> _byShortcut = [];

    public KeyMap(ISettingsService settings)
    {
        _settings = settings;
        settings.Changed += setting => { if (setting == BrowserSettings.Shortcuts) Load(); };
        Load();
    }

    public event EventHandler? Changed;

    /// <summary>Receives the next keys instead of the command they belong to, while the user chooses a combination.</summary>
    public Action<Shortcut>? Listener { get; set; }

    public bool IsChanged(string id) => _own.ContainsKey(id);

    /// <summary>The first one is shown in menus.</summary>
    public IReadOnlyList<Shortcut> Get(string id) => [.. (_own.GetValueOrDefault(id) ?? BrowserCommands.Get(id).Shortcuts).Where(s => _byShortcut.GetValueOrDefault(s)?.Id == id)];

    public string GetText(string id) => Get(id) is { Count: > 0 } shortcuts ? shortcuts[0].ToString() : "";

    public BrowserCommand? Find(Shortcut shortcut) => _byShortcut.GetValueOrDefault(shortcut);

    /// <returns>Why a combination cannot be used, or null.</returns>
    public static string? GetProblem(Shortcut shortcut)
    {
        var isSpecial = shortcut.Key is >= Key.F1 and <= Key.F24 or >= Key.BrowserBack and <= Key.LaunchApplication2;
        return OfText.Contains(shortcut) ? "This combination belongs to editing text."
            : shortcut == new Shortcut(Key.Escape, ModifierKeys.Shift) ? null
            : shortcut.Key is Key.Escape or Key.None or Key.DeadCharProcessed or Key.ImeProcessed ? "This key cannot be used."
            : !isSpecial && (shortcut.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0 ? "Use Ctrl or Alt together with a key, so it does not get in the way of typing." : null;
    }

    /// <summary>Gives a command another combination and takes it away from the one that had it.</summary>
    public void Add(string id, Shortcut shortcut)
    {
        var own = new Dictionary<string, IReadOnlyList<Shortcut>>(_own);
        if (Find(shortcut) is { } other && other.Id != id) own[other.Id] = [.. Get(other.Id).Where(s => s != shortcut)];
        own[id] = [.. Get(id).Where(s => s != shortcut), shortcut];
        Save(own);
    }

    public void Remove(string id, Shortcut shortcut) => Save(new(_own) { [id] = [.. Get(id).Where(s => s != shortcut)] });

    /// <summary>Goes back to the default keys of a command, also if another one uses them now.</summary>
    public void Reset(string id)
    {
        var own = new Dictionary<string, IReadOnlyList<Shortcut>>(_own);
        own.Remove(id);
        var defaults = BrowserCommands.Get(id).Shortcuts;
        foreach (var (other, shortcuts) in own.ToList()) if (shortcuts.Any(defaults.Contains)) own[other] = [.. shortcuts.Where(s => !defaults.Contains(s))];
        Save(own);
    }

    public void ResetAll() => _settings.Reset(BrowserSettings.Shortcuts);

    private void Save(Dictionary<string, IReadOnlyList<Shortcut>> own)
    {
        // What equals the default is not a change.
        foreach (var id in own.Keys.ToList()) if (own[id].SequenceEqual(BrowserCommands.Get(id).Shortcuts)) own.Remove(id);
        _settings.Set(BrowserSettings.Shortcuts, own.Count == 0 ? "" : JsonSerializer.Serialize(own.ToDictionary(p => p.Key, p => p.Value.Select(s => s.ToString()))));
    }

    private void Load()
    {
        // Commands and keys of another version are left out.
        _own = (KeyLists.Read(_settings.Get(BrowserSettings.Shortcuts)) ?? new Dictionary<string, string[]>()).Where(p => BrowserCommands.Contains(p.Key))
            .ToDictionary(p => p.Key, p => (IReadOnlyList<Shortcut>)[.. p.Value.Select(Shortcut.TryParse).OfType<Shortcut>()]);
        _byShortcut = [];
        foreach (var (id, shortcuts) in _own) foreach (var shortcut in shortcuts) _byShortcut.TryAdd(shortcut, BrowserCommands.Get(id));
        foreach (var command in BrowserCommands.All.Where(c => !_own.ContainsKey(c.Id))) foreach (var shortcut in command.Shortcuts) _byShortcut.TryAdd(shortcut, command);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>Which movement of the mouse with the right button held runs which command.</summary>
public static class GestureMap
{
    /// <summary>Movements are written as their directions: L, R, U and D.</summary>
    public static IReadOnlyDictionary<string, string> Defaults { get; } = new Dictionary<string, string>
    {
        ["L"] = "page.back", ["R"] = "page.forward", ["U"] = "tab.new", ["D"] = "window.focusMode", ["UD"] = "page.reload", ["DR"] = "tab.close", ["DL"] = "tab.reopen", ["UL"] = "tab.previous", ["UR"] = "tab.next",
        ["LU"] = "", ["LD"] = "", ["RU"] = "", ["RD"] = "", ["DU"] = "", ["LR"] = "", ["RL"] = "",
    };

    public static BrowserCommand? Find(ISettingsService settings, string movement) => GetId(settings, movement) is { Length: > 0 } id ? BrowserCommands.Get(id) : null;

    public static string GetId(ISettingsService settings, string movement)
    {
        var id = KeyLists.Read(settings.Get(BrowserSettings.Gestures)) is { } own && own.TryGetValue(movement, out var changed) ? changed.FirstOrDefault() ?? "" : Defaults.GetValueOrDefault(movement, "");
        return BrowserCommands.Contains(id) ? id : "";
    }

    public static void Set(ISettingsService settings, string movement, string id)
    {
        var own = KeyLists.Read(settings.Get(BrowserSettings.Gestures)) is { } known ? new Dictionary<string, string[]>(known) : [];
        if (Defaults[movement] == id) own.Remove(movement);
        else own[movement] = [id];
        settings.Set(BrowserSettings.Gestures, own.Count == 0 ? "" : JsonSerializer.Serialize(own));
    }

    public static string ToArrows(string movement) => string.Concat(movement.Select(d => d switch { 'L' => '←', 'R' => '→', 'U' => '↑', _ => '↓' }));
}
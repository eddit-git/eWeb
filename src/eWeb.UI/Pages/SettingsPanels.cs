using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.UI.Shell;

namespace eWeb.UI.Pages;

public sealed record ProfileRow(Profile Profile, bool IsRunning, bool IsStartup)
{
    public string Initial => Profile.Name[..1].ToUpperInvariant();
    public string Status => (IsRunning ? "In use" : "Not running") + (IsStartup ? ", opens at startup" : "");
}

/// <summary>Creates, renames and deletes profiles.</summary>
public sealed partial class ProfilesPanel : ObservableObject, IDisposable
{
    public static IReadOnlyList<string> Colors { get; } = [.. TabColors.All.Select(c => c.Value)];

    private readonly IWindowManager _shell;

    public ProfilesPanel(TabViewModel tab)
    {
        _shell = tab.Owner?.Shell ?? throw new InvalidOperationException("The settings page needs a window.");
        _shell.Profiles.Changed += OnProfilesChanged;
        Refresh();
    }

    [ObservableProperty] public partial IReadOnlyList<ProfileRow> Profiles { get; private set; } = [];

    public void Dispose() => _shell.Profiles.Changed -= OnProfilesChanged;

    [RelayCommand]
    private void Create()
    {
        if (_shell.Dialogs.Ask("New profile", "Each profile has its own cookies, history, settings and sign-ins.", "", "Create", ValidateName) is not { } name) return;
        var unused = Colors.FirstOrDefault(c => _shell.Profiles.Profiles.All(p => p.Color != c)) ?? Colors[0];
        _shell.Profiles.Create(name.Trim(), unused);
    }

    [RelayCommand]
    private void Rename(ProfileRow row)
    {
        if (_shell.Dialogs.Ask("Rename profile", "", row.Profile.Name, "Rename", ValidateName) is { } name) _shell.Profiles.Update(row.Profile with { Name = name.Trim() });
    }

    [RelayCommand]
    private void ChangeColor(ProfileRow row)
    {
        var index = Colors.ToList().IndexOf(row.Profile.Color);
        _shell.Profiles.Update(row.Profile with { Color = Colors[(index + 1) % Colors.Count] });
    }

    [RelayCommand] private void UseAtStartup(ProfileRow row) => _shell.Profiles.SetCurrent(row.Profile);
    [RelayCommand] private Task Open(ProfileRow row) => _shell.OpenProfileAsync(row.Profile);

    [RelayCommand]
    private async Task Delete(ProfileRow row)
    {
        if (_shell.Profiles.Profiles.Count == 1)
        {
            _shell.Dialogs.Inform("This is the only profile", "Create another profile before deleting this one.");
            return;
        }
        if (_shell.Dialogs.Confirm($"Delete {row.Profile.Name}?", "Its history, cookies, sign-ins and settings will be permanently deleted from this PC. This cannot be undone.", "Delete profile", isDangerous: true))
            await _shell.DeleteProfileAsync(row.Profile);
    }

    private static string? ValidateName(string name) => string.IsNullOrWhiteSpace(name) ? "Enter a name." : name.Trim().Length > 40 ? "Use at most 40 characters." : null;

    private void OnProfilesChanged(object? sender, EventArgs e) => Refresh();

    private void Refresh() => Profiles = [.. _shell.Profiles.Profiles.Select(p =>
        new ProfileRow(p, _shell.Windows.Any(w => w.Context.Profile.Id == p.Id), p.Id == _shell.Profiles.Current.Id))];
}

/// <summary>Lists search engines and lets the user add their own.</summary>
public sealed partial class SearchEnginesPanel : ObservableObject
{
    private readonly ProfileContext _context;

    public SearchEnginesPanel(ProfileContext context)
    {
        _context = context;
        Refresh();
    }

    [ObservableProperty] public partial IReadOnlyList<SearchEngineRow> Engines { get; private set; } = [];
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string Keyword { get; set; } = "";
    [ObservableProperty] public partial string Address { get; set; } = "";
    [ObservableProperty] public partial string Error { get; private set; } = "";

    [RelayCommand]
    private async Task Add()
    {
        Error = await _context.SearchEngines.AddAsync(Name.Trim(), Keyword.Trim(), Address.Trim()) ?? "";
        if (Error.Length > 0) return;
        Name = Keyword = Address = "";
        Refresh();
    }

    [RelayCommand]
    private async Task Remove(SearchEngineRow row)
    {
        await _context.SearchEngines.RemoveAsync(row.Engine);
        Refresh();
    }

    private void Refresh() => Engines = [.. _context.SearchEngines.All.Select(e => new SearchEngineRow(e, !SearchEngine.BuiltIn.Contains(e)))];
}

public sealed record SearchEngineRow(SearchEngine Engine, bool CanRemove);

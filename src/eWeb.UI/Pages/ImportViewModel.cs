using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Backup;
using eWeb.UI.Shell;

namespace eWeb.UI.Pages;

/// <summary>eweb://import: takes over what other browsers on this PC keep.</summary>
public sealed partial class ImportViewModel : ObservableObject
{
    private readonly TabViewModel _tab;

    public ImportViewModel(TabViewModel tab)
    {
        _tab = tab;
        _ = FindAsync();
    }

    [ObservableProperty] public partial IReadOnlyList<ForeignProfile> Profiles { get; private set; } = [];
    [ObservableProperty] public partial bool HasNone { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEngines), nameof(PasswordSteps), nameof(Summary))]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    public partial ForeignProfile? Chosen { get; set; }

    [ObservableProperty] public partial bool TakesBookmarks { get; set; } = true;
    [ObservableProperty] public partial bool TakesHistory { get; set; } = true;
    [ObservableProperty] public partial bool TakesEngines { get; set; } = true;
    [ObservableProperty] public partial bool TakesSettings { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty] public partial string Message { get; private set; } = "";
    [ObservableProperty] public partial string Error { get; private set; } = "";

    public string Summary => Chosen is { } chosen ? $"From {chosen.Browser}, profile {chosen.Name}" : "";

    /// <summary>Firefox keeps its search engines in a format of its own.</summary>
    public bool HasEngines => Chosen is { IsFirefox: false };

    public string PasswordSteps => Chosen?.Browser switch
    {
        null => "",
        "Firefox" => "In Firefox, open about:logins, choose the menu with three dots and Export passwords.",
        "Microsoft Edge" => "In Edge, open edge://wallet/passwords, choose the menu with three dots and Export passwords.",
        "Vivaldi" => "In Vivaldi, open chrome://password-manager/settings and choose Export passwords.",
        "Brave" => "In Brave, open brave://password-manager/settings and choose Export passwords.",
        _ => "In Chrome, open chrome://password-manager/settings and choose Export passwords.",
    };

    private bool CanImport => Chosen is not null && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanImport))]
    private async Task ImportAsync()
    {
        if (Chosen is not { } profile) return;
        var parts = (TakesBookmarks ? ImportParts.Bookmarks : 0) | (TakesHistory ? ImportParts.History : 0) | (TakesEngines && HasEngines ? ImportParts.SearchEngines : 0) | (TakesSettings ? ImportParts.Settings : 0);
        if (parts == ImportParts.None) { Error = "Choose at least one part."; return; }
        (IsBusy, Message, Error) = (true, "", "");
        try
        {
            var result = await _tab.Context.Import.ImportAsync(profile, parts);
            List<string> done = [];
            if (parts.HasFlag(ImportParts.Bookmarks)) done.Add(Count(result.Bookmarks, "bookmark"));
            if (parts.HasFlag(ImportParts.History)) done.Add(Count(result.Visits, "visit"));
            if (parts.HasFlag(ImportParts.SearchEngines)) done.Add(Count(result.SearchEngines, "search engine"));
            Message = (done.Count > 0 ? $"Added: {string.Join(", ", done)}." : "") + (result.Settings.Count > 0 ? $" Settings taken over: {string.Join(", ", result.Settings)}." : parts.HasFlag(ImportParts.Settings) ? " No setting had to be changed." : "");
            Error = string.Join(" ", result.Problems);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void OpenPasswords() => _tab.Owner?.OpenInternal("passwords");

    [RelayCommand]
    private void OpenBookmarks() => _tab.Owner?.OpenInternal("bookmarks");

    private static string Count(int number, string what) => number == 1 ? $"1 {what}" : $"{number:N0} {what}s";

    private async Task FindAsync()
    {
        Profiles = await _tab.Context.Import.FindAsync();
        Chosen = Profiles.Count > 0 ? Profiles[0] : null;
        HasNone = Profiles.Count == 0;
    }
}
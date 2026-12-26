using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace eWeb.UI.Shell;

/// <summary>The find-in-page bar of one window.</summary>
public sealed partial class FindViewModel(BrowserWindowViewModel window) : ObservableObject
{
    private Uri? _searchedAddress;

    [ObservableProperty] public partial bool IsOpen { get; private set; }
    [ObservableProperty] public partial string Text { get; set; } = "";
    [ObservableProperty] public partial bool MatchCase { get; set; }

    public string Status => Text.Length == 0 || window.ActiveTab?.FindStatus is not { } status ? ""
        : status.MatchCount == 0 ? "No matches" : $"{status.ActiveMatch} of {status.MatchCount}";

    public event EventHandler? FocusRequested;

    public void Open()
    {
        IsOpen = true;
        _ = SearchAsync();
        FocusRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    public void Close()
    {
        if (!IsOpen) return;
        IsOpen = false;
        window.ActiveTab.View?.StopFinding();
        window.FocusPage();
    }

    [RelayCommand]
    public void Next(bool backwards)
    {
        if (!IsOpen) Open();
        else window.ActiveTab.View?.FindNext(backwards);
    }

    internal void OnTabChanged(TabViewModel? previous)
    {
        previous?.View?.StopFinding();
        IsOpen = false;
    }

    internal void OnPageChanged()
    {
        // A new page invalidates the old matches.
        if (IsOpen && window.ActiveTab.Address != _searchedAddress && !window.ActiveTab.IsLoading) _ = SearchAsync();
        OnPropertyChanged(nameof(Status));
    }

    partial void OnTextChanged(string value) => _ = SearchAsync();
    partial void OnMatchCaseChanged(bool value) => _ = SearchAsync();

    private async Task SearchAsync()
    {
        if (!IsOpen || window.ActiveTab.View is not { } view) return;
        _searchedAddress = window.ActiveTab.Address;
        await view.FindAsync(Text, MatchCase);
        OnPropertyChanged(nameof(Status));
    }
}

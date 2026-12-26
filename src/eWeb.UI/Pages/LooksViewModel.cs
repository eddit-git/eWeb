using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.UI.Shell;

namespace eWeb.UI.Pages;

/// <summary>The sites that look different from how they were made, and the rules behind that.</summary>
public sealed partial class LooksViewModel : ObservableObject, IDisposable
{
    private readonly IDialogs _dialogs;
    private readonly ISiteLookStore _looks;

    public LooksViewModel(TabViewModel tab)
    {
        _dialogs = tab.Owner?.Shell.Dialogs ?? throw new InvalidOperationException("The page for looks needs a window.");
        _looks = tab.Context.SiteLooks;
        General = new SettingItem(BrowserSettings.DarkenWebsites, tab.Context, _dialogs);
        Rows = new ObservableCollection<SiteLook>(_looks.All);
        _looks.Changed += OnChanged;
    }

    public SettingItem General { get; }
    public ObservableCollection<SiteLook> Rows { get; }

    public IReadOnlyList<SettingChoice> Darknesses { get; } = [new(SiteDarkness.General, "As set above"), new(SiteDarkness.Darkened, "Darkened"), new(SiteDarkness.Original, "Original colors")];

    /// <summary>The site being edited. Empty until one is chosen.</summary>
    [ObservableProperty] public partial string Host { get; private set; } = "";
    [ObservableProperty] public partial SiteDarkness Darkness { get; set; }
    [ObservableProperty] public partial string Css { get; set; } = "";
    [ObservableProperty] public partial string NewHost { get; set; } = "";
    [ObservableProperty] public partial string Error { get; private set; } = "";

    public void Edit(string host)
    {
        var look = _looks.Find(host);
        (Host, Darkness, Css, Error) = (host, look?.Darkness ?? SiteDarkness.General, look?.Css ?? "", "");
    }

    public void Dispose() => _looks.Changed -= OnChanged;

    [RelayCommand] private void Open(SiteLook look) => Edit(look.Host);
    [RelayCommand] private void Cancel() => Host = "";
    [RelayCommand] private Task Remove(SiteLook look) => _looks.SetAsync(new SiteLook(look.Host, SiteDarkness.General, ""));

    [RelayCommand]
    private void Add()
    {
        if (AddressParser.Parse(NewHost) is not { Scheme: "http" or "https" } address) { Error = "Enter a site such as example.com."; return; }
        NewHost = "";
        Edit(address.IdnHost.ToLowerInvariant());
    }

    [RelayCommand]
    private async Task Save()
    {
        var css = Css.Trim();
        if (css.Length > SiteLook.MaxCss) { Error = $"The rules are longer than {SiteLook.MaxCss:N0} characters."; return; }
        var known = _looks.Find(Host);
        if (css.Length > 0 && css != known?.Css)
        {
            var loads = css.Contains("url(", StringComparison.OrdinalIgnoreCase) || css.Contains("image-set(", StringComparison.OrdinalIgnoreCase);
            if (!_dialogs.Confirm($"Use these rules on {Host}?", "They change how the site looks whenever you open it, and can hide or move anything on it. Only use rules that you wrote or understand."
                + (loads ? " These rules also load files from the addresses in them, which tells those servers that you opened the site." : ""), "Use them")) return;
        }
        await _looks.SetAsync(new SiteLook(Host, Darkness, css));
        Host = "";
    }

    private void OnChanged(object? sender, EventArgs e)
    {
        Rows.Clear();
        foreach (var look in _looks.All) Rows.Add(look);
    }
}
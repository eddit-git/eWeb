using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;

namespace eWeb.UI.Shell;

/// <summary>One permission of one site, with the choices that make sense for it.</summary>
public sealed partial class PermissionRow : ObservableObject
{
    private const string General = "Default";

    private readonly IPermissionService _permissions;
    private readonly string _origin;
    private readonly bool _isPrivate;

    public PermissionRow(IPermissionService permissions, PermissionInfo info, string origin, bool isPrivate)
    {
        (_permissions, Info, _origin, _isPrivate) = (permissions, info, origin, isPrivate);
        Choices =
        [
            new(General, $"Default ({Describe(permissions.GetDefault(info.Kind)).ToLowerInvariant()})"),
            .. info.CanAlwaysAllow ? [new SettingChoice(PermissionDecision.Allow, "Allow")] : Array.Empty<SettingChoice>(),
            new(PermissionDecision.Block, "Block"),
        ];
    }

    public PermissionInfo Info { get; }
    public IReadOnlyList<SettingChoice> Choices { get; }

    public object Value
    {
        get => _permissions.GetOwn(Info.Kind, _origin, _isPrivate) is { } decision && Choices.Any(c => c.Value.Equals(decision)) ? decision : General;
        set
        {
            if (value is null || value.Equals(Value)) return;
            _ = _permissions.SetAsync(Info.Kind, _origin, value as PermissionDecision?, isTemporary: false, _isPrivate);
            OnPropertyChanged();
        }
    }

    public static string Describe(PermissionDecision decision) => decision switch { PermissionDecision.Ask => "Ask", PermissionDecision.Allow => "Allow", _ => "Block" };
}

/// <summary>What the active site may do and keep.</summary>
public sealed partial class SiteMenuViewModel(BrowserWindowViewModel window) : ObservableObject
{
    private const string General = "Default";

    private static readonly SitePermission[] Always = [SitePermission.JavaScript, SitePermission.Sound, SitePermission.Popups];

    private string _site = "";

    [ObservableProperty] public partial bool IsWebPage { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<PermissionRow> Rows { get; private set; } = [];

    /// <summary>Private windows forget everything anyway.</summary>
    public bool HasCookieRule => IsWebPage && !window.IsPrivate;

    public IReadOnlyList<SettingChoice> CookieRules { get; } = [new(General, "Default"), .. BrowserSettings.CookieRule.Choices];

    public object CookieRule
    {
        get => window.Context.SiteData.Rules.FirstOrDefault(r => r.Site == _site) is { } rule ? rule.Rule : General;
        set
        {
            if (value is not null && !value.Equals(CookieRule)) _ = window.Context.SiteData.SetRuleAsync(_site, value as CookieRule?);
        }
    }

    public bool HasLook => window.LookHost is not null;

    public IReadOnlyList<SettingChoice> Darknesses { get; } = [new(SiteDarkness.General, "Default"), new(SiteDarkness.Darkened, "Darkened"), new(SiteDarkness.Original, "Original")];

    public object Darkness
    {
        get => window.LookHost is { } host && window.Context.SiteLooks.Find(host) is { } look ? look.Darkness : SiteDarkness.General;
        set
        {
            if (value is not SiteDarkness darkness || value.Equals(Darkness) || window.LookHost is not { } host) return;
            _ = window.Context.SiteLooks.SetAsync((window.Context.SiteLooks.Find(host) ?? new SiteLook(host, darkness, "")) with { Darkness = darkness });
        }
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(HasLook));
        OnPropertyChanged(nameof(Darkness));
        var tab = window.ActiveTab;
        var permissions = window.Context.Permissions;
        var origin = tab.Content == TabContent.Page ? SiteOrigin.Of(tab.Address) : null;
        IsWebPage = origin is not null;
        _site = origin is null ? "" : window.Context.SiteData.GetSite(tab.Address.IdnHost.ToLowerInvariant());
        Rows = origin is null ? [] : [.. PermissionInfo.All.Where(p => Always.Contains(p.Kind) || permissions.GetOwn(p.Kind, origin, window.IsPrivate) is not null)
            .Select(p => new PermissionRow(permissions, p, origin, window.IsPrivate))];
        OnPropertyChanged(nameof(HasCookieRule));
        OnPropertyChanged(nameof(CookieRule));
    }

    [RelayCommand] private void EditLook() => window.EditLook();
    [RelayCommand] private void OpenPermissions() => window.OpenInternal("permissions");
    [RelayCommand] private void OpenData() => window.OpenInternal(_site.Length > 0 ? $"cookies/{_site}" : "cookies");
}

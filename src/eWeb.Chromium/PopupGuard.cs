using System.Text.Json;
using eWeb.Core;
using Microsoft.Web.WebView2.Core;

namespace eWeb.Chromium;

/// <summary>Keeps one page from opening others that the user did not ask for, and from using a click to leave for another site.</summary>
internal sealed class PopupGuard(CoreWebView2 core, IPageShield shield, Func<Uri, bool> isAllowed)
{
    private static readonly TimeSpan SwapTime = TimeSpan.FromSeconds(3), WatchTime = TimeSpan.FromSeconds(10), AnswerTime = TimeSpan.FromMilliseconds(300), LeaveTime = TimeSpan.FromSeconds(1);

    // Some sites lay a link nobody can see over the whole page or player. A large one counts only if it shows something.
    private const string IsLinkVisible = """
        (() => {
          const link = [...document.querySelectorAll(':hover')].reverse().find(e => e.matches('a[href], area[href]'));
          if (!link) return true;
          const box = link.getBoundingClientRect();
          if (box.width * box.height < innerWidth * innerHeight / 4) return true;
          let opacity = 1;
          for (let e = link; e; e = e.parentElement) opacity *= getComputedStyle(e).opacity;
          if (opacity < 0.1) return false;
          return !!link.innerText?.trim() || !!link.querySelector('img, svg, video, picture, canvas')
            || [link, ...link.querySelectorAll('*')].some(e => getComputedStyle(e).backgroundImage !== 'none');
        })()
        """;

    private Uri? _link;
    private DateTime? _linkLeft;
    private Task<bool> _isLinkVisible = Task.FromResult(true);
    private DateTime _lastPopup;

    // Set for a page that another one opened, until it is clear where it leads.
    private Uri? _opener;
    private Uri? _openerLink;
    private DateTime? _watchedUntil;

    /// <summary>The link under the pointer changed. Chromium reports this for every frame, and the page cannot invent it.</summary>
    public void OnLinkChanged(Uri? page)
    {
        var text = core.StatusBarText;
        // Where a finger touches, there is no pointer that stays.
        _linkLeft = text.Length == 0 ? DateTime.UtcNow : null;
        if (text.Length == 0) return;
        // Written for people: without http://, and with readable characters.
        if (!text.Contains(":/", StringComparison.Ordinal)) text = "http://" + text;
        _link = Uri.TryCreate(text, UriKind.Absolute, out var link) && link.Scheme is "http" or "https" ? link : null;
        _isLinkVisible = _link is not null && page is not null && Protects(page) && shield.GetSite(_link.IdnHost) != shield.GetSite(page.IdnHost) ? AskAsync() : Task.FromResult(true);
    }

    /// <summary>The user or eWeb itself decided where to go, so nothing of this belongs to a popup any more.</summary>
    public void Forget() => (_opener, _lastPopup) = (null, default);

    /// <summary>Judges a page that a click opens.</summary>
    /// <param name="link">The link that was really clicked, for <see cref="Watch"/>.</param>
    public async Task<(PopupVerdict Verdict, Uri? Link)> JudgeAsync(Uri? address, Uri page, bool isDialog)
    {
        if (!Protects(page)) return (PopupVerdict.Open, null);
        _lastPopup = DateTime.UtcNow;
        var link = Link;
        // The page may stand still until it gets an answer, and then cannot give one.
        if (link is not null && await Task.WhenAny(_isLinkVisible, Task.Delay(AnswerTime)) == _isLinkVisible && !await _isLinkVisible) link = null;
        return (PopupRules.Judge(address, page, link, isDialog, shield.GetSite), link);
    }

    public void Watch(Uri opener, Uri? link) => (_opener, _openerLink, _watchedUntil) = (opener, link, null);

    /// <summary>Whether this page was opened by a click elsewhere and now leads to a site that the user did not choose.</summary>
    public bool IsUnwantedPopup(Uri target)
    {
        if (_opener is not { } opener || target.Scheme is not ("http" or "https")) return false;
        _watchedUntil ??= DateTime.UtcNow + WatchTime;
        if (DateTime.UtcNow > _watchedUntil) { _opener = null; return false; }
        return !PopupRules.IsExpected(target, opener, _openerLink, shield.GetSite) && !PopupRules.IsExpected(target, opener, Link, shield.GetSite);
    }

    /// <summary>Whether the page opened what the user wanted in a new tab, and uses the old one for something else.</summary>
    public bool IsSwap(CoreWebView2NavigationStartingEventArgs e, Uri target, Uri? page)
    {
        if (page is null || DateTime.UtcNow - _lastPopup > SwapTime || e.IsRedirected || e.NavigationKind != CoreWebView2NavigationKind.NewDocument || !Protects(page)) return false;
        return !PopupRules.IsExpected(target, page, Link, shield.GetSite);
    }

    private Uri? Link => _linkLeft is { } left && DateTime.UtcNow - left > LeaveTime ? null : _link;

    private bool Protects(Uri page) => shield.GetProtection(page).Level != ProtectionLevel.Disabled && !isAllowed(page);

    private async Task<bool> AskAsync()
    {
        try { return await PageWorld.RunAsync(core, IsLinkVisible) is not { ValueKind: JsonValueKind.False }; }
        // The page went away while it was asked.
        catch (Exception ex) when (WebViewPage.IsEngineFailure(ex)) { return true; }
    }
}
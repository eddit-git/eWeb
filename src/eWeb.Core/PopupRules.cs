namespace eWeb.Core;

public enum PopupVerdict
{
    Open,

    /// <summary>Open it, but stop it if it turns out to lead to another site.</summary>
    Watch,
    Block,
}

/// <summary>
/// Tells pages the user asked for from those that a site opens because the user clicked anywhere. Chromium accepts both,
/// because all it checks is whether there was a click at all.
/// </summary>
public static class PopupRules
{
    // Buttons that open these are common and wanted, and cannot be told apart from the others in any other way.
    private static readonly HashSet<string> Partners = new(StringComparer.Ordinal)
    {
        // Sign-in
        "accounts.google.com", "accounts.youtube.com", "appleid.apple.com", "login.microsoftonline.com", "login.live.com", "github.com", "gitlab.com", "discord.com", "id.twitch.tv",
        "steamcommunity.com", "login.yahoo.com", "oauth.telegram.org", "auth0.com", "okta.com", "accounts.spotify.com",
        "firebaseapp.com", "web.app", "clerk.accounts.dev", "supabase.co", "b2clogin.com", "auth.openai.com", "tiktok.com", "tiktokv.com",
        // Sign-in and sharing
        "facebook.com", "x.com", "twitter.com", "linkedin.com", "reddit.com", "pinterest.com", "api.whatsapp.com", "web.whatsapp.com", "wa.me", "t.me",
        // Payment
        "paypal.com", "checkout.stripe.com", "pay.google.com", "klarna.com", "payu.com", "przelewy24.pl", "tpay.com",
    };

    /// <param name="address">Where the new page leads, or null if the site did not say yet.</param>
    /// <param name="page">The page that opens it.</param>
    /// <param name="link">The link that the user really clicked, or null.</param>
    /// <param name="isDialog">The site asked for a window of a certain size, as it does for a sign-in.</param>
    /// <param name="getSite">Returns the part of a host that one owner registered.</param>
    public static PopupVerdict Judge(Uri? address, Uri page, Uri? link, bool isDialog, Func<string, string> getSite)
    {
        if (!IsWeb(address)) return PopupVerdict.Watch;
        if (link is not null && IsSameAddress(address!, link)) return PopupVerdict.Open;
        if (IsExpected(address!, page, link, getSite)) return IsSameSite(address!, page, getSite) && !isDialog ? PopupVerdict.Watch : PopupVerdict.Open;
        return PopupVerdict.Block;
    }

    /// <summary>Whether a page may lead there without having been told to: its own site, the site of the clicked link, or a partner.</summary>
    public static bool IsExpected(Uri address, Uri page, Uri? link, Func<string, string> getSite) =>
        !IsWeb(address) || IsSameSite(address, page, getSite) || (link is not null && IsSameSite(address, link, getSite)) || IsPartner(address) || IsAuthFlow(address);

    public static bool IsAuthFlow(Uri address) =>
        address.Scheme == "https" &&
        (address.AbsolutePath.Contains("/__/auth/", StringComparison.OrdinalIgnoreCase) ||
         address.AbsolutePath.Contains("/oauth", StringComparison.OrdinalIgnoreCase) ||
         address.AbsolutePath.Contains("/passport/", StringComparison.OrdinalIgnoreCase));

    private static bool IsWeb(Uri? address) => address is { Scheme: "http" or "https" };

    private static bool IsSameAddress(Uri one, Uri other) => Plain(one) == Plain(other);

    // The engine shows links without the escapes that the address itself has.
    private static string Plain(Uri address) => Uri.UnescapeDataString(address.GetLeftPart(UriPartial.Query));

    private static bool IsSameSite(Uri one, Uri other, Func<string, string> getSite) => IsWeb(other) && getSite(one.IdnHost.ToLowerInvariant()) == getSite(other.IdnHost.ToLowerInvariant());

    public static bool IsPartner(Uri address)
    {
        if (address.Scheme != "https") return false;
        for (var host = address.IdnHost.ToLowerInvariant(); ; host = host[(host.IndexOf('.') + 1)..])
        {
            if (Partners.Contains(host)) return true;
            if (!host.Contains('.')) return false;
        }
    }
}
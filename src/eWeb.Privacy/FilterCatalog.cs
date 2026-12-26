using eWeb.Core;

namespace eWeb.Privacy;

/// <summary>
/// The lists eWeb offers. Nothing is bundled: each list is downloaded from its authors, whose licenses apply to it.
/// </summary>
public static class FilterCatalog
{
    private const string EasyListLicense = "GPL 3 or CC BY-SA 3.0";

    public static IReadOnlyList<FilterList> All { get; } =
    [
        new("easylist", "EasyList", "https://easylist.to/easylist/easylist.txt", BlockCategory.Advertising, EasyListLicense, "https://easylist.to/"),
        new("easyprivacy", "EasyPrivacy", "https://easylist.to/easylist/easyprivacy.txt", BlockCategory.Tracking, EasyListLicense, "https://easylist.to/"),
        new("peter-lowe", "Peter Lowe's ad and tracking servers", "https://pgl.yoyo.org/adservers/serverlist.php?hostformat=adblockplus&showintro=1&mimetype=plaintext", BlockCategory.Advertising, "Set by its author", "https://pgl.yoyo.org/adservers/"),
        new("urlhaus", "Malicious sites (URLhaus)", "https://malware-filter.gitlab.io/malware-filter/urlhaus-filter-agh-online.txt", BlockCategory.Malware, "CC0 and MIT", "https://gitlab.com/malware-filter/urlhaus-filter"),
        new("urlhaus-full", "Malicious addresses, including single files on known sites (URLhaus, 20 MB)", "https://malware-filter.gitlab.io/malware-filter/urlhaus-filter-online.txt", BlockCategory.Malware, "CC0 and MIT", "https://gitlab.com/malware-filter/urlhaus-filter"),
        new("adguard-base", "AdGuard Base (includes EasyList)", "https://filters.adtidy.org/extension/ublock/filters/2.txt", BlockCategory.Advertising, "GPL 3", "https://github.com/AdguardTeam/AdguardFilters"),
        new("adguard-tracking", "AdGuard Tracking Protection", "https://filters.adtidy.org/extension/ublock/filters/3.txt", BlockCategory.Tracking, "GPL 3", "https://github.com/AdguardTeam/AdguardFilters"),
        new("fanboy-social", "Fanboy's Social Blocking List", "https://easylist.to/easylist/fanboy-social.txt", BlockCategory.Social, EasyListLicense, "https://easylist.to/"),
        new("adguard-social", "AdGuard Social Media", "https://filters.adtidy.org/extension/ublock/filters/4.txt", BlockCategory.Social, "GPL 3", "https://github.com/AdguardTeam/AdguardFilters"),
        new("fanboy-annoyance", "Fanboy's Annoyance List (cookie notices, popups)", "https://secure.fanboy.co.nz/fanboy-annoyance.txt", BlockCategory.Annoyance, "CC BY 3.0", "https://easylist.to/"),
        Regional("easylist-polish", "EasyList Polish", "easylistpolish.txt", "pl"),
        new("polish-cert", "Polish ad filters (Certyficate IT)", "https://raw.githubusercontent.com/MajkiIT/polish-ads-filter/master/polish-adblock-filters/adblock.txt", BlockCategory.Advertising, "CC BY-NC-SA 4.0", "https://www.certyficate.it/") { Region = "pl" },
        new("easylist-germany", "EasyList Germany", "https://easylist.to/easylistgermany/easylistgermany.txt", BlockCategory.Advertising, EasyListLicense, "https://easylist.to/") { Region = "de" },
        Regional("liste-fr", "Liste FR", "liste_fr.txt", "fr", "CC BY-SA 3.0"),
        Regional("easylist-spanish", "EasyList Spanish", "easylistspanish.txt", "es"),
        Regional("easylist-italy", "EasyList Italy", "easylistitaly.txt", "it"),
        Regional("easylist-dutch", "EasyList Dutch", "easylistdutch.txt", "nl"),
        Regional("ruadlist", "RuAdList (Russian and Ukrainian)", "ruadlist.txt", "ru", "CC BY 3.0"),
    ];

    /// <summary>The list that tells registered domains apart. Always kept, because third-party rules depend on it.</summary>
    internal static FilterList PublicSuffixes { get; } =
        new("public-suffix", "Public Suffix List", "https://publicsuffix.org/list/public_suffix_list.dat", BlockCategory.Custom, "MPL 2.0", "https://publicsuffix.org/");

    /// <summary>On until the user decides otherwise: the general lists and the one for the Windows language.</summary>
    public static bool IsOnByDefault(FilterList list, string language) =>
        list.Id is "easylist" or "easyprivacy" or "peter-lowe" or "urlhaus" || (list.Region == language && list.Id != "polish-cert");

    private static FilterList Regional(string id, string name, string file, string region, string license = EasyListLicense) =>
        new(id, name, "https://easylist-downloads.adblockplus.org/" + file, BlockCategory.Advertising, license, "https://easylist.to/") { Region = region };
}

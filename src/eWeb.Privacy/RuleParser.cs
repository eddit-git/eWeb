using System.Net;
using eWeb.Core;

namespace eWeb.Privacy;

/// <summary>A rule that hides elements.</summary>
internal sealed record HidingRule(string Selector, DomainLimit Pages, bool IsException, IReadOnlyList<HidingStep>? Steps);

/// <summary>
/// Reads Adblock Plus, EasyList, uBlock Origin and hosts-file syntax. FILTERS.md lists what is supported.
/// A rule with any part that is not understood is skipped completely: applying half of it could block too much.
/// </summary>
internal static class RuleParser
{
    public enum Outcome { Ignored, Network, Hiding, Disabled, Unsupported }

    private static readonly DomainLimit Everywhere = new([], []);
    private static readonly string[] HidingMarkers = ["#@?#", "#@$#", "#@%#", "#$?#", "#@#", "#?#", "#$#", "#%#", "##"];

    private static readonly Dictionary<string, ResourceKind> KindNames = new()
    {
        ["script"] = ResourceKind.Script, ["image"] = ResourceKind.Image, ["stylesheet"] = ResourceKind.Stylesheet, ["css"] = ResourceKind.Stylesheet,
        ["object"] = ResourceKind.Other, ["object-subrequest"] = ResourceKind.Other, ["other"] = ResourceKind.Other,
        ["xmlhttprequest"] = ResourceKind.Fetch, ["xhr"] = ResourceKind.Fetch, ["subdocument"] = ResourceKind.Frame, ["frame"] = ResourceKind.Frame,
        ["ping"] = ResourceKind.Ping, ["beacon"] = ResourceKind.Ping, ["websocket"] = ResourceKind.WebSocket, ["media"] = ResourceKind.Media, ["font"] = ResourceKind.Font,
        ["popup"] = ResourceKind.Popup, ["popunder"] = ResourceKind.Popup, ["document"] = ResourceKind.Document, ["doc"] = ResourceKind.Document, ["all"] = ResourceKind.All,
    };

    /// <param name="category">Lists of malicious sites mean the site itself, not only what other pages load from it.</param>
    public static Outcome Parse(string line, int listIndex, BlockCategory category, out NetworkRule? network, out HidingRule? hiding)
    {
        network = null;
        hiding = null;
        line = line.Trim();
        if (line.Length < 3 || line[0] is '!' or '[') return Outcome.Ignored;

        if (FindHidingMarker(line) is (var at, var marker) && !(at == 0 && marker == "##" && line[2] is '#' or ' '))
        {
            hiding = ParseHiding(line, at, marker);
            return hiding is null ? Outcome.Unsupported : Outcome.Hiding;
        }
        // A comment in a hosts file.
        if (line[0] == '#') return Outcome.Ignored;
        if (TryParseHostsLine(line, listIndex, category == BlockCategory.Malware ? ResourceKind.All : ResourceKind.Subresources, out network)) return network is null ? Outcome.Ignored : Outcome.Network;

        network = ParseNetwork(line, listIndex, category == BlockCategory.Malware ? ResourceKind.All : ResourceKind.Subresources, out var isBadFilter);
        return network is null ? Outcome.Unsupported : isBadFilter ? Outcome.Disabled : Outcome.Network;
    }

    // ---- Requests ----

    private static NetworkRule? ParseNetwork(string text, int listIndex, ResourceKind defaultKinds, out bool isBadFilter)
    {
        isBadFilter = false;
        var rest = text;
        var isException = rest.StartsWith("@@", StringComparison.Ordinal);
        if (isException) rest = rest[2..];

        var options = "";
        var split = FindOptions(rest);
        if (split >= 0) (rest, options) = (rest[..split], rest[(split + 1)..]);

        ResourceKind included = 0, excluded = 0;
        bool? thirdParty = null;
        bool matchesCase = false, isImportant = false;
        DomainLimit? pages = null;
        string[] exceptHosts = [];
        var exempts = PageExemption.None;

        foreach (var option in options.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var isNegated = option[0] == '~';
            var name = isNegated ? option[1..] : option;
            var value = "";
            if (name.IndexOf('=') is >= 0 and var equals) (name, value) = (name[..equals], name[(equals + 1)..]);
            name = name.ToLowerInvariant();
            if (KindNames.TryGetValue(name, out var kind))
            {
                if (isNegated) excluded |= kind;
                else if (isException && kind == ResourceKind.Document) exempts |= PageExemption.Requests | PageExemption.Hiding;
                else included |= kind;
                continue;
            }
            switch (name)
            {
                case "third-party" or "3p": thirdParty = !isNegated; break;
                case "first-party" or "1p": thirdParty = isNegated; break;
                case "match-case": matchesCase = true; break;
                case "important": isImportant = true; break;
                case "badfilter": isBadFilter = true; break;
                case "domain" or "from":
                    if (ParseDomains(value, '|') is not { } limit) return null;
                    pages = limit;
                    break;
                case "denyallow":
                    if (ParseDomains(value, '|') is not { Exclude.Length: 0 } hosts) return null;
                    exceptHosts = hosts.Include;
                    break;
                case "elemhide" or "ehide" when isException: exempts |= PageExemption.Hiding; break;
                case "generichide" or "ghide" when isException: exempts |= PageExemption.GenericHiding; break;
                case "specifichide" or "shide" when isException: exempts |= PageExemption.SpecificHiding; break;
                // These block and then offer a harmless replacement. eWeb only blocks.
                case "redirect" or "rewrite" when !isException: break;
                // uBlock Origin allows padding such as "_____".
                case var padding when padding.All(c => c == '_'): break;
                default: return null;
            }
        }

        var kinds = included != 0 ? included & ~excluded
            : excluded != 0 ? ResourceKind.Subresources & ~excluded
            : exempts != 0 ? ResourceKind.None : defaultKinds;
        if (kinds == 0 && exempts == 0) return null;

        string? expression = null;
        string[] parts = [];
        bool atHost = false, atStart = false, atEnd = false;
        if (IsExpression(rest)) expression = rest[1..^1];
        // A bare name or address stands for that host, as in uBlock Origin.
        else if (IsHost(rest)) (parts, atHost) = ([rest.ToLowerInvariant() + "^"], true);
        else
        {
            if (rest.StartsWith("||", StringComparison.Ordinal)) { atHost = true; rest = rest[2..]; }
            else if (rest.StartsWith('|')) { atStart = true; rest = rest[1..]; }
            if (rest.EndsWith('|')) { atEnd = true; rest = rest[..^1]; }
            if (rest.StartsWith('*')) atHost = atStart = false;
            if (rest.EndsWith('*')) atEnd = false;
            if (rest.AsSpan().IndexOfAny(" \t|") >= 0) return null;
            parts = (matchesCase ? rest : rest.ToLowerInvariant()).Split('*', StringSplitOptions.RemoveEmptyEntries);
            // Blocking everything on every page is never what a list means.
            if (parts.Sum(p => p.Count(c => c != '^')) < 2 && pages is not { Include.Length: > 0 }) return null;
        }

        return new()
        {
            Text = text, ListIndex = listIndex, IsException = isException, IsImportant = isImportant, MatchesCase = matchesCase, Kinds = kinds, Exempts = exempts,
            ThirdParty = thirdParty, Pages = pages, ExceptHosts = exceptHosts, Expression = expression, Parts = parts, AtHost = atHost, AtStart = atStart, AtEnd = atEnd,
        };
    }

    private static bool IsHost(string pattern) =>
        pattern.Contains('.') && pattern.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-') && char.IsAsciiLetterOrDigit(pattern[0]) && (char.IsAsciiDigit(pattern[^1]) ? IPAddress.TryParse(pattern, out _) : char.IsAsciiLetter(pattern[^1]) && !IsFileName(pattern));

    /// <summary>Some lists write "popunder.js" without a slash and mean a file.</summary>
    private static bool IsFileName(string pattern) => Path.GetExtension(pattern) is ".js" or ".gif" or ".png" or ".jpg" or ".css" or ".php" or ".html" or ".htm" or ".swf" or ".aspx" or ".svg";

    private static bool IsExpression(string pattern) => pattern.Length > 2 && pattern[0] == '/' && pattern[^1] == '/';

    /// <summary>The '$' that begins the options, as opposed to one inside an address or expression.</summary>
    private static int FindOptions(string rule)
    {
        for (var at = rule.LastIndexOf('$'); at >= 0; at = at == 0 ? -1 : rule.LastIndexOf('$', at - 1))
        {
            var first = rule.AsSpan(at + 1);
            if (first.IndexOfAny(',', '=') is >= 0 and var end) first = first[..end];
            if (first.Length == 0) continue;
            var looksRight = true;
            foreach (var c in first) looksRight &= char.IsAsciiLetterOrDigit(c) || c is '~' or '-' or '_';
            if (looksRight) return at;
        }
        return -1;
    }

    private static DomainLimit? ParseDomains(string text, char separator)
    {
        List<string> include = [], exclude = [];
        foreach (var entry in text.Split(separator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var isNegated = entry[0] == '~';
            var domain = (isNegated ? entry[1..] : entry).ToLowerInvariant();
            if (domain.Length == 0 || domain[..^1].AsSpan().IndexOfAny("*/ [") >= 0 || (domain[^1] == '*' && !domain.EndsWith(".*", StringComparison.Ordinal))) return null;
            if (!domain.All(char.IsAscii))
            {
                try { domain = new System.Globalization.IdnMapping().GetAscii(domain); }
                catch (ArgumentException) { return null; }
            }
            (isNegated ? exclude : include).Add(domain);
        }
        return include.Count + exclude.Count == 0 ? null : new([.. include], [.. exclude]);
    }

    private static bool TryParseHostsLine(string line, int listIndex, ResourceKind kinds, out NetworkRule? rule)
    {
        rule = null;
        if (!char.IsAsciiDigit(line[0]) && line[0] != ':') return false;
        var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 2 || !IPAddress.TryParse(fields[0], out _)) return false;
        var host = fields[1].ToLowerInvariant();
        if (host.Contains('.') && Uri.CheckHostName(host) == UriHostNameType.Dns && !host.EndsWith(".localdomain", StringComparison.Ordinal))
            rule = new() { Text = line, ListIndex = listIndex, Parts = [host + "^"], AtHost = true, Kinds = kinds };
        return true;
    }

    // ---- Elements ----

    private static (int At, string Marker)? FindHidingMarker(string line)
    {
        for (var i = line.IndexOf('#'); i >= 0 && i < line.Length - 1; i = line.IndexOf('#', i + 1))
        {
            // The marker follows a list of domains. Anything else before it means the '#' belongs to an address.
            if (line.AsSpan(0, i).IndexOfAny("/$|^=") >= 0) return null;
            foreach (var marker in HidingMarkers)
                if (line.AsSpan(i).StartsWith(marker)) return (i, marker);
        }
        return null;
    }

    private static HidingRule? ParseHiding(string line, int at, string marker)
    {
        // The other markers insert styles and scripts, which eWeb does not accept from lists.
        if (marker is not ("##" or "#@#" or "#?#" or "#@?#")) return null;
        var pages = at == 0 ? Everywhere : ParseDomains(line[..at], ',');
        var selector = line[(at + marker.Length)..].Trim();
        if (pages is null || !IsSafe(selector)) return null;
        // "##+js(...)" injects scripts and "##^" edits the page source.
        if (selector[0] is '+' or '^') return null;

        var isException = marker.Contains('@');
        var steps = ProceduralSelector.Parse(selector, out var isSupported);
        if (!isSupported) return null;
        // Searching every page for text would be slow, so these rules must name their sites.
        if (steps is not null && !isException && pages.Include.Length == 0) return null;
        return new(selector, pages, isException, steps);
    }

    /// <summary>A selector is placed in a style sheet, so it must not be able to end its own rule and begin another.</summary>
    private static bool IsSafe(string selector) =>
        selector.Length > 0 && selector[^1] != '\\' && selector.AsSpan().IndexOfAny("{};\r\n\f") < 0 && !selector.Contains("/*", StringComparison.Ordinal);
}

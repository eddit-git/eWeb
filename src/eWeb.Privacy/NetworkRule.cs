using System.Text.RegularExpressions;
using eWeb.Core;

namespace eWeb.Privacy;

/// <summary>One address with everything rules look at, prepared once per request.</summary>
internal readonly struct RequestInfo
{
    public RequestInfo(Uri address, ResourceKind kind, string pageHost, PublicSuffixes suffixes)
    {
        // Rules are written against the address without its fragment, which is never sent.
        Url = address.GetComponents(UriComponents.SchemeAndServer | UriComponents.PathAndQuery, UriFormat.UriEscaped);
        Lower = Url.ToLowerInvariant();
        Host = address.IdnHost.ToLowerInvariant();
        Kind = kind;
        PageHost = pageHost;
        HostStart = Lower.IndexOf("://", StringComparison.Ordinal) + 3;
        IsThirdParty = suffixes.GetSite(Host) != suffixes.GetSite(pageHost);
    }

    public string Url { get; }
    public string Lower { get; }
    public string Host { get; }
    public int HostStart { get; }
    public ResourceKind Kind { get; }
    public string PageHost { get; }
    public bool IsThirdParty { get; }
}

/// <summary>The pages a rule is limited to.</summary>
internal sealed record DomainLimit(string[] Include, string[] Exclude)
{
    public bool Allows(string host)
    {
        foreach (var domain in Exclude) if (Matches(host, domain)) return false;
        if (Include.Length == 0) return true;
        foreach (var domain in Include) if (Matches(host, domain)) return true;
        return false;
    }

    /// <param name="domain">A domain covering its subdomains, or a name such as "google.*" for every ending.</param>
    public static bool Matches(string host, string domain)
    {
        if (domain.EndsWith(".*", StringComparison.Ordinal))
        {
            var at = host.AsSpan().IndexOf(domain.AsSpan(0, domain.Length - 1));
            return at == 0 || (at > 0 && host[at - 1] == '.');
        }
        return host.Length == domain.Length ? host == domain
            : host.Length > domain.Length && host[host.Length - domain.Length - 1] == '.' && host.EndsWith(domain, StringComparison.Ordinal);
    }
}

/// <summary>What an exception rule can switch off for a whole page.</summary>
[Flags]
internal enum PageExemption { None = 0, Requests = 1, GenericHiding = 2, SpecificHiding = 4, Hiding = GenericHiding | SpecificHiding }

/// <summary>A rule that blocks or allows requests.</summary>
internal sealed class NetworkRule
{
    private static readonly TimeSpan RegexLimit = TimeSpan.FromMilliseconds(50);

    private Regex? _regex;
    private bool _isBroken;

    public required string Text { get; init; }
    public required int ListIndex { get; init; }
    public bool IsException { get; init; }
    public bool IsImportant { get; init; }
    public bool MatchesCase { get; init; }
    public ResourceKind Kinds { get; init; } = ResourceKind.Subresources;
    public PageExemption Exempts { get; init; }

    /// <summary>True for third-party requests only, false for first-party only.</summary>
    public bool? ThirdParty { get; init; }

    public DomainLimit? Pages { get; init; }
    public string[] ExceptHosts { get; init; } = [];

    /// <summary>The address must contain these in order. '^' stands for a separator.</summary>
    public string[] Parts { get; init; } = [];

    /// <summary>The first part starts at a label of the host name.</summary>
    public bool AtHost { get; init; }

    public bool AtStart { get; init; }
    public bool AtEnd { get; init; }

    /// <summary>A regular expression, compiled when it is first needed.</summary>
    public string? Expression { get; init; }

    /// <summary>Candidates for the word the rule is filed under. Only needed while an index is built.</summary>
    public uint[]? Words { get; set; }

    public bool IsMatch(in RequestInfo request) => (Kinds & request.Kind) != 0 && IsMatchIgnoringKind(request);

    public bool IsMatchIgnoringKind(in RequestInfo request)
    {
        if (ThirdParty is { } third && third != request.IsThirdParty) return false;
        if (Pages is not null && !Pages.Allows(request.PageHost)) return false;
        foreach (var host in ExceptHosts) if (DomainLimit.Matches(request.Host, host)) return false;
        return Expression is null ? MatchesPattern(request) : MatchesExpression(request.Url);
    }

    private bool MatchesPattern(in RequestInfo request)
    {
        if (Parts.Length == 0) return true;
        var url = MatchesCase ? request.Url : request.Lower;
        if (!AtHost) return MatchFrom(url, 0, AtStart);

        var end = request.HostStart + request.Host.Length;
        for (var start = request.HostStart; start < end;)
        {
            if (MatchFrom(url, start, true)) return true;
            var dot = url.IndexOf('.', start, end - start);
            if (dot < 0) return false;
            start = dot + 1;
        }
        return false;
    }

    private bool MatchFrom(string url, int position, bool isAnchored)
    {
        for (var i = 0; i < Parts.Length; i++)
        {
            var part = Parts[i];
            var mustEnd = AtEnd && i == Parts.Length - 1;
            if (i == 0 && isAnchored)
            {
                if (!MatchesAt(url, position, part, out position)) return false;
                if (mustEnd) return position == url.Length;
            }
            else if (mustEnd)
            {
                // A separator at the very end may also stand for the end of the address.
                for (var start = Math.Max(position, url.Length - part.Length); start <= url.Length; start++)
                    if (MatchesAt(url, start, part, out var end) && end == url.Length) return true;
                return false;
            }
            else if (!Find(url, ref position, part)) return false;
        }
        return true;
    }

    private static bool Find(string url, ref int position, string part)
    {
        var separator = part.IndexOf('^');
        if (separator < 0)
        {
            var found = url.IndexOf(part, position, StringComparison.Ordinal);
            if (found < 0) return false;
            position = found + part.Length;
            return true;
        }
        for (var start = position; start <= url.Length; start++)
        {
            if (separator > 0)
            {
                var offset = url.AsSpan(start).IndexOf(part.AsSpan(0, separator));
                if (offset < 0) return false;
                start += offset;
            }
            if (!MatchesAt(url, start, part, out var end)) continue;
            position = end;
            return true;
        }
        return false;
    }

    private static bool MatchesAt(string url, int start, string part, out int end)
    {
        end = start;
        foreach (var expected in part)
        {
            if (end >= url.Length)
            {
                if (expected != '^') return false;
                continue;
            }
            var actual = url[end];
            if (expected == '^' ? !IsSeparator(actual) : actual != expected) return false;
            end++;
        }
        return true;
    }

    private static bool IsSeparator(char c) => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.' or '%') && char.IsAscii(c);

    private bool MatchesExpression(string url)
    {
        if (_isBroken) return false;
        try
        {
            _regex ??= new Regex(Expression!, MatchesCase ? RegexOptions.ECMAScript : RegexOptions.ECMAScript | RegexOptions.IgnoreCase, RegexLimit);
            return _regex.IsMatch(url);
        }
        // Lists are written by strangers. A slow or invalid expression must not hold up every page.
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
        {
            _isBroken = true;
            return false;
        }
    }
}

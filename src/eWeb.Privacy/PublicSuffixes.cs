using System.Globalization;

namespace eWeb.Privacy;

/// <summary>
/// Finds the part of a host name that one owner registered, such as example.co.uk, which decides what counts as third-party.
/// Until the list from publicsuffix.org has been downloaded, a short built-in set covers common endings.
/// </summary>
public sealed class PublicSuffixes
{
    private const string Common = """
        co.uk org.uk ac.uk gov.uk ltd.uk me.uk net.uk com.au net.au org.au edu.au gov.au co.nz org.nz net.nz co.jp ne.jp or.jp ac.jp go.jp
        co.kr or.kr go.kr com.br net.br org.br gov.br com.cn net.cn org.cn gov.cn com.tw org.tw com.hk com.sg com.my com.tr gov.tr com.mx com.ar
        co.in net.in org.in gov.in co.il org.il co.za org.za com.ua com.pl net.pl org.pl edu.pl gov.pl waw.pl com.pt com.es com.gr com.ph com.vn co.th co.id
        github.io gitlab.io blogspot.com cloudfront.net herokuapp.com netlify.app vercel.app pages.dev workers.dev web.app firebaseapp.com azurewebsites.net
        """;

    private readonly HashSet<string> _rules;
    private readonly HashSet<string> _wildcards;
    private readonly HashSet<string> _exceptions;

    private PublicSuffixes(HashSet<string> rules, HashSet<string> wildcards, HashSet<string> exceptions) =>
        (_rules, _wildcards, _exceptions) = (rules, wildcards, exceptions);

    public static PublicSuffixes BuiltIn { get; } = new([.. Common.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)], [], []);

    /// <summary>Reads the format of publicsuffix.org.</summary>
    /// <exception cref="FormatException">The text is not a public suffix list.</exception>
    public static PublicSuffixes Parse(string text)
    {
        HashSet<string> rules = [], wildcards = [], exceptions = [];
        var idn = new IdnMapping();
        foreach (var raw in text.AsSpan().EnumerateLines())
        {
            var line = raw.Trim();
            if (line.IsEmpty || line.StartsWith("//")) continue;
            var target = rules;
            if (line.StartsWith("*.")) { target = wildcards; line = line[2..]; }
            else if (line[0] == '!') { target = exceptions; line = line[1..]; }
            try { target.Add(idn.GetAscii(line.ToString()).ToLowerInvariant()); }
            catch (ArgumentException) { throw new FormatException("This is not a public suffix list."); }
        }
        if (!rules.Contains("com") || !rules.Contains("co.uk")) throw new FormatException("This is not a public suffix list.");
        return new(rules, wildcards, exceptions);
    }

    /// <summary>The registrable domain of a lower case host. IP addresses and public suffixes themselves are returned unchanged.</summary>
    public string GetSite(string host)
    {
        if (host.Length == 0 || host[0] == '[' || char.IsAsciiDigit(host[^1])) return host;
        var previous = host;
        // From the longest candidate to the shortest, remembering the one before it.
        for (var rest = host; ; )
        {
            if (_exceptions.Contains(rest)) return rest;
            var dot = rest.IndexOf('.');
            if (dot < 0 || _rules.Contains(rest) || _wildcards.Contains(rest[(dot + 1)..])) return previous;
            previous = rest;
            rest = rest[(dot + 1)..];
        }
    }
}

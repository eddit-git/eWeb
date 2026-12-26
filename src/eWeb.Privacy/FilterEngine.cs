using System.Runtime.InteropServices;
using System.Text;
using eWeb.Core;

namespace eWeb.Privacy;

internal sealed record ListSource(string Name, BlockCategory Category, string Text);

/// <param name="Unsupported">Lines skipped because of their syntax.</param>
internal sealed record ListSummary(int Rules, int Unsupported);

/// <summary>
/// An immutable set of rules. Requests are matched by looking up the words of their address, so only a handful
/// of the many thousand rules are ever compared with one request.
/// </summary>
internal sealed class FilterEngine
{
    private readonly (string Name, BlockCategory Category)[] _lists;
    private readonly PublicSuffixes _suffixes;
    private readonly RuleIndex _important = new(), _blocks = new(), _exceptions = new(), _exemptions = new();

    private readonly Dictionary<string, List<HidingRule>> _hidingByName = [];
    private readonly Dictionary<string, List<HidingRule>> _hidingByDomain = [];
    private readonly Dictionary<string, List<HidingRule>> _hidingExceptions = [];
    private readonly List<HidingRule> _hidingAlways = [];
    private readonly string _alwaysCss;

    public static FilterEngine Empty { get; } = new([], PublicSuffixes.BuiltIn);

    public FilterEngine(IReadOnlyList<ListSource> lists, PublicSuffixes suffixes)
    {
        _lists = [.. lists.Select(l => (l.Name, l.Category))];
        _suffixes = suffixes;
        List<NetworkRule> network = [];
        List<HidingRule> hiding = [];
        HashSet<string> disabled = [];
        var counts = new (int Rules, int Unsupported)[lists.Count];
        var chunks = lists.SelectMany((list, i) => Split(list.Text).Select(range => (List: i, Text: list.Text, Range: range)));
        foreach (var (i, parsed) in chunks.AsParallel().AsOrdered().Select(c => (c.List, Parse(c.Text.AsSpan(c.Range), c.List, lists[c.List].Category))))
        {
            network.AddRange(parsed.Network);
            hiding.AddRange(parsed.Hiding);
            disabled.UnionWith(parsed.Disabled);
            counts[i] = (counts[i].Rules + parsed.Network.Count + parsed.Hiding.Count + parsed.Disabled.Count, counts[i].Unsupported + parsed.Unsupported);
        }
        Summaries = [.. counts.Select(c => new ListSummary(c.Rules, c.Unsupported))];

        foreach (var rule in network)
        {
            if (disabled.Contains(rule.Text)) continue;
            if (rule.Exempts != 0) _exemptions.Add(rule);
            if (rule.Kinds != 0) (rule.IsException ? _exceptions : rule.IsImportant ? _important : _blocks).Add(rule);
        }
        foreach (var index in new[] { _important, _blocks, _exceptions, _exemptions }) index.Build();
        foreach (var rule in network) rule.Words = null;

        // An exception without a site cancels the same rule everywhere.
        var cancelled = hiding.Where(r => r.IsException && r.Pages.Include.Length == 0).Select(r => r.Selector).ToHashSet();
        foreach (var rule in hiding)
        {
            if (rule.IsException) foreach (var domain in rule.Pages.Include) Add(_hidingExceptions, domain, rule);
            else if (cancelled.Contains(rule.Selector)) continue;
            else if (rule.Pages.Include.Length > 0) foreach (var domain in rule.Pages.Include) Add(_hidingByDomain, domain, rule);
            else if (GetLeadingName(rule.Selector) is { } name) Add(_hidingByName, name, rule);
            else _hidingAlways.Add(rule);
        }
        _alwaysCss = ToCss(_hidingAlways.Where(r => r.Pages.Exclude.Length == 0).Select(r => r.Selector));
    }

    public IReadOnlyList<ListSummary> Summaries { get; }

    public string GetSite(string host) => _suffixes.GetSite(host);

    public BlockedRequest? Check(Uri address, ResourceKind kind, string pageHost)
    {
        var request = new RequestInfo(address, kind, pageHost, _suffixes);
        var words = RuleIndex.GetWords(request.Lower, stackalloc uint[96]);
        var rule = _important.Find(request, words);
        if (rule is null)
        {
            rule = _blocks.Find(request, words);
            if (rule is null || _exceptions.Find(request, words) is not null) return null;
        }
        var list = _lists[rule.ListIndex];
        return new(address, kind, list.Category, rule.Text, list.Name);
    }

    /// <summary>What exception rules switch off on a page.</summary>
    public PageExemption GetExemptions(Uri page)
    {
        if (page.Scheme is not ("http" or "https")) return PageExemption.None;
        var request = new RequestInfo(page, ResourceKind.Document, page.IdnHost.ToLowerInvariant(), _suffixes);
        return _exemptions.FindExemptions(request, RuleIndex.GetWords(request.Lower, stackalloc uint[96]));
    }

    public HidingRules GetHidingRules(string host, IReadOnlyCollection<string> names, bool isFirst, PageExemption exemptions)
    {
        var css = new StringBuilder();
        List<IReadOnlyList<HidingStep>> procedures = [];
        var exceptions = FindForHost(_hidingExceptions, host).Where(r => r.Pages.Allows(host)).Select(r => r.Selector).ToHashSet();

        if (!exemptions.HasFlag(PageExemption.GenericHiding))
        {
            if (isFirst)
            {
                // Nearly every site has no exceptions, so the long common part is prepared in advance.
                if (exceptions.Count == 0) css.Append(_alwaysCss);
                else css.Append(ToCss(_hidingAlways.Where(r => r.Pages.Exclude.Length == 0 && !exceptions.Contains(r.Selector)).Select(r => r.Selector)));
                Append(_hidingAlways.Where(r => r.Pages.Exclude.Length > 0));
            }
            foreach (var name in names)
                if (_hidingByName.TryGetValue(name, out var rules)) Append(rules);
        }
        if (isFirst && !exemptions.HasFlag(PageExemption.SpecificHiding)) Append(FindForHost(_hidingByDomain, host));
        return css.Length == 0 && procedures.Count == 0 ? HidingRules.Empty : new(css.ToString(), procedures);

        void Append(IEnumerable<HidingRule> rules)
        {
            foreach (var rule in rules)
            {
                if (!rule.Pages.Allows(host) || exceptions.Contains(rule.Selector)) continue;
                if (rule.Steps is not null) procedures.Add(rule.Steps);
                else css.Append(rule.Selector).Append(HideSuffix);
            }
        }
    }

    private sealed record ParsedChunk(List<NetworkRule> Network, List<HidingRule> Hiding, List<string> Disabled, int Unsupported);

    private static ParsedChunk Parse(ReadOnlySpan<char> text, int listIndex, BlockCategory category)
    {
        List<NetworkRule> network = [];
        List<HidingRule> hiding = [];
        List<string> disabled = [];
        var unsupported = 0;
        foreach (var line in text.EnumerateLines())
        {
            switch (RuleParser.Parse(line.ToString(), listIndex, category, out var networkRule, out var hidingRule))
            {
                case RuleParser.Outcome.Network:
                    networkRule!.Words = RuleIndex.GetKeys(networkRule);
                    network.Add(networkRule);
                    break;
                case RuleParser.Outcome.Hiding: hiding.Add(hidingRule!); break;
                case RuleParser.Outcome.Disabled: disabled.Add(WithoutBadFilter(networkRule!.Text)); break;
                case RuleParser.Outcome.Unsupported: unsupported++; break;
            }
        }
        return new(network, hiding, disabled, unsupported);
    }

    /// <summary>Cuts a list at line ends into pieces that are parsed in parallel.</summary>
    private static IEnumerable<Range> Split(string text)
    {
        const int Size = 256 * 1024;
        for (var start = 0; start < text.Length;)
        {
            var end = start + Size < text.Length ? text.IndexOf('\n', start + Size) : -1;
            end = end < 0 ? text.Length : end + 1;
            yield return start..end;
            start = end;
        }
    }

    private const string HideSuffix = "{display:none!important}\n";

    private static string ToCss(IEnumerable<string> selectors) => string.Concat(selectors.Select(s => s + HideSuffix));

    private static IEnumerable<HidingRule> FindForHost(Dictionary<string, List<HidingRule>> rules, string host)
    {
        for (var rest = host; rest.Length > 0; rest = rest.IndexOf('.') is >= 0 and var dot ? rest[(dot + 1)..] : "")
        {
            if (rules.TryGetValue(rest, out var found)) foreach (var rule in found) yield return rule;
            // "google.*" covers google.com as well as google.co.uk.
            for (var end = rest.IndexOf('.'); end > 0; end = rest.IndexOf('.', end + 1))
                if (rules.TryGetValue(rest[..end] + ".*", out found)) foreach (var rule in found) yield return rule;
        }
    }

    /// <summary>The class or id a selector begins with. Only pages that use it need the rule.</summary>
    private static string? GetLeadingName(string selector)
    {
        if (selector[0] is not ('.' or '#')) return null;
        var end = 1;
        while (end < selector.Length && (char.IsLetterOrDigit(selector[end]) || selector[end] is '-' or '_')) end++;
        // An escaped character or a list of alternatives cannot be reduced to one name.
        return end == 1 || (end < selector.Length && selector[end] == '\\') || selector.Contains(',') ? null : selector[..end];
    }

    private static void Add(Dictionary<string, List<HidingRule>> rules, string key, HidingRule rule)
    {
        ref var list = ref CollectionsMarshal.GetValueRefOrAddDefault(rules, key, out _);
        (list ??= []).Add(rule);
    }

    private static string WithoutBadFilter(string rule) => rule.Replace(",badfilter", "", StringComparison.OrdinalIgnoreCase).Replace("$badfilter", "", StringComparison.OrdinalIgnoreCase).Replace("badfilter,", "", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Files each rule under its rarest word, so a request only meets rules that share a word with it.</summary>
internal sealed class RuleIndex
{
    private const int MinimumWord = 2;

    // These are in nearly every address and would make useless keys.
    private static readonly HashSet<uint> TooCommon = [.. new[] { "http", "https", "www", "com" }.Select(w => Hash(w))];

    private List<NetworkRule> _pending = [];
    private readonly Dictionary<uint, NetworkRule[]> _byWord = [];
    private NetworkRule[] _rest = [];

    public void Add(NetworkRule rule) => _pending.Add(rule);

    public void Build()
    {
        Dictionary<uint, int> frequency = [];
        foreach (var rule in _pending)
            foreach (var word in rule.Words!) CollectionsMarshal.GetValueRefOrAddDefault(frequency, word, out _)++;

        List<NetworkRule> rest = [];
        foreach (var rule in _pending)
        {
            if (rule.Words!.Length == 0) { rest.Add(rule); continue; }
            var (best, count) = (0u, int.MaxValue);
            foreach (var word in rule.Words) if (frequency[word] is var uses && uses < count) (best, count) = (word, uses);
            // Most words have one rule, so growing by one is cheaper than keeping lists.
            ref var group = ref CollectionsMarshal.GetValueRefOrAddDefault(_byWord, best, out _);
            group = group is null ? [rule] : [.. group, rule];
        }
        _rest = [.. rest];
        _pending = [];
    }

    public NetworkRule? Find(in RequestInfo request, ReadOnlySpan<uint> words)
    {
        foreach (var word in words)
            if (_byWord.TryGetValue(word, out var rules))
                foreach (var rule in rules)
                    if (rule.IsMatch(request)) return rule;
        foreach (var rule in _rest)
            if (rule.IsMatch(request)) return rule;
        return null;
    }

    public PageExemption FindExemptions(in RequestInfo request, ReadOnlySpan<uint> words)
    {
        var result = PageExemption.None;
        foreach (var word in words)
            if (_byWord.TryGetValue(word, out var rules))
                foreach (var rule in rules)
                    if (rule.IsMatchIgnoringKind(request)) result |= rule.Exempts;
        foreach (var rule in _rest)
            if (rule.IsMatchIgnoringKind(request)) result |= rule.Exempts;
        return result;
    }

    /// <summary>Hashes every word of an address. Addresses with more words than fit are cut, which only affects extreme lengths.</summary>
    public static ReadOnlySpan<uint> GetWords(string url, Span<uint> buffer)
    {
        var count = 0;
        for (var start = 0; start < url.Length && count < buffer.Length; start++)
        {
            var end = start;
            while (end < url.Length && IsWord(url[end])) end++;
            if (end - start >= MinimumWord) buffer[count++] = Hash(url.AsSpan(start, end - start));
            start = end;
        }
        return buffer[..count];
    }

    /// <summary>The words an address must contain in full for the rule to match.</summary>
    public static uint[] GetKeys(NetworkRule rule)
    {
        List<uint> keys = [];
        for (var p = 0; p < rule.Parts.Length; p++)
        {
            var part = rule.Parts[p];
            for (var start = 0; start < part.Length; start++)
            {
                var end = start;
                while (end < part.Length && IsWord(part[end])) end++;
                // A word at the open edge of a pattern may be only a piece of the word in the address.
                var startsWhole = start > 0 || (p == 0 && (rule.AtHost || rule.AtStart));
                var endsWhole = end < part.Length || (p == rule.Parts.Length - 1 && rule.AtEnd);
                if (end - start >= MinimumWord && startsWhole && endsWhole)
                {
                    // The index is searched in lower case even for rules that match case.
                    var key = Hash(part.AsSpan(start, end - start).ToString().ToLowerInvariant());
                    if (!TooCommon.Contains(key)) keys.Add(key);
                }
                start = end;
            }
        }
        return [.. keys];
    }

    private static bool IsWord(char c) => char.IsAsciiLetterOrDigit(c) || c == '%';

    private static uint Hash(ReadOnlySpan<char> word)
    {
        // FNV-1a. A collision only costs one extra comparison.
        var hash = 2166136261u;
        foreach (var c in word) hash = (hash ^ c) * 16777619;
        return hash;
    }
}

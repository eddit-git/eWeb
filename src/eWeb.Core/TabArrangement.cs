namespace eWeb.Core;

/// <summary>What decides where a tab may stand.</summary>
public sealed record TabPlace(Guid Id, bool IsPinned = false, Guid? GroupId = null, Guid? ParentId = null);

/// <summary>Keeps the order of tabs sensible: pinned ones first, groups together, and tabs below the one they came from.</summary>
public static class TabArrangement
{
    /// <param name="nests">Whether tabs stand directly after the one they came from.</param>
    /// <returns>The same tabs in their final order. Groups and parents that make no sense are removed.</returns>
    public static IReadOnlyList<TabPlace> Arrange(IReadOnlyList<TabPlace> tabs, bool nests)
    {
        var pinned = tabs.Where(t => t.IsPinned).Select(t => t with { GroupId = null, ParentId = null });
        var loose = tabs.Where(t => !t.IsPinned).ToDictionary(t => t.Id);
        foreach (var id in loose.Keys.ToList())
            if (!HasValidParent(loose[id], loose)) loose[id] = loose[id] with { ParentId = null };

        var order = tabs.Where(t => !t.IsPinned).Select(t => loose[t.Id]).ToList();
        if (nests)
        {
            var children = order.ToLookup(t => t.ParentId);
            order = [.. children[null].SelectMany(WithDescendants)];

            IEnumerable<TabPlace> WithDescendants(TabPlace tab) => children[tab.Id].SelectMany(WithDescendants).Prepend(tab);
        }
        // A group stands where its first tab is.
        return [.. pinned, .. order.GroupBy(t => t.GroupId ?? t.Id).SelectMany(g => g)];
    }

    /// <summary>How many tabs lie above this one.</summary>
    public static int GetDepth(TabPlace tab, IReadOnlyDictionary<Guid, TabPlace> tabs)
    {
        var depth = 0;
        while (tab.ParentId is { } parent && tabs.TryGetValue(parent, out var next) && depth < tabs.Count) (tab, depth) = (next, depth + 1);
        return depth;
    }

    /// <summary>Where a tab belongs after it was put between two others, so that no branch is torn apart.</summary>
    /// <param name="previous">The visible tab before it in the same group, or null.</param>
    /// <param name="next">The visible tab after it in the same group, or null.</param>
    public static Guid? ChooseParent(TabPlace tab, TabPlace? previous, TabPlace? next, IReadOnlyDictionary<Guid, TabPlace> tabs)
    {
        if (previous is null || previous.IsPinned) return null;
        // From the tab above up to its root, but not further than the branch that goes on below.
        var allowed = new List<Guid?>();
        for (Guid? id = previous.Id; ; id = id is { } known && tabs.TryGetValue(known, out var above) ? above.ParentId : null)
        {
            allowed.Add(id);
            if (id is null || (next is not null && next.ParentId == id) || allowed.Count > tabs.Count) break;
        }
        return allowed.Contains(tab.ParentId) && tab.ParentId != tab.Id ? tab.ParentId : allowed[^1];
    }

    private static bool HasValidParent(TabPlace tab, Dictionary<Guid, TabPlace> tabs)
    {
        if (tab.ParentId is not { } first || !tabs.TryGetValue(first, out var parent) || parent.GroupId != tab.GroupId) return false;
        var seen = new HashSet<Guid> { tab.Id };
        for (TabPlace? above = parent; above is not null; above = above.ParentId is { } id ? tabs.GetValueOrDefault(id) : null)
            if (!seen.Add(above.Id)) return false;
        return true;
    }
}

/// <summary>Colors to tell groups, workspaces and profiles apart.</summary>
public static class TabColors
{
    public static IReadOnlyList<TabColor> All { get; } =
    [
        new("Blue", "#1E90FF"), new("Violet", "#7064FF"), new("Sky", "#38BDF8"), new("Green", "#34D399"),
        new("Yellow", "#FBBF24"), new("Red", "#F87171"), new("Pink", "#F472B6"), new("Grey", "#94A7BF"),
    ];

    /// <summary>The first color that is not taken yet.</summary>
    public static string Unused(IEnumerable<string> taken) => (All.ExceptBy(taken, c => c.Value).FirstOrDefault() ?? All[0]).Value;

    public static bool IsColor(string? value) => All.Any(c => c.Value == value);
}

public sealed record TabColor(string Name, string Value);

/// <summary>Puts tabs of certain sites into a group by themselves.</summary>
/// <param name="Pattern">A site such as example.com, which includes its subdomains, optionally with the beginning of a path.</param>
public sealed record TabRule(string Pattern, string Group, string Color)
{
    public bool Matches(Uri address)
    {
        if (address.Scheme is not ("http" or "https")) return false;
        var slash = Pattern.IndexOf('/');
        var host = slash < 0 ? Pattern : Pattern[..slash];
        return (address.IdnHost.Equals(host, StringComparison.OrdinalIgnoreCase) || address.IdnHost.EndsWith("." + host, StringComparison.OrdinalIgnoreCase))
            && (slash < 0 || address.AbsolutePath.StartsWith(Pattern[slash..], StringComparison.OrdinalIgnoreCase));
    }

    /// <returns>The pattern as it is stored, or null if it names no site.</returns>
    public static string? Clean(string text)
    {
        text = text.Trim();
        if (text.StartsWith("*.", StringComparison.Ordinal)) text = text[2..];
        if (!text.Contains("://")) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https") || address.IdnHost.Length == 0 || address.IdnHost.Contains('*')) return null;
        var host = address.IdnHost.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? address.IdnHost[4..] : address.IdnHost;
        return host.ToLowerInvariant() + address.AbsolutePath.TrimEnd('/');
    }
}

/// <summary>A list of sites in one line of text.</summary>
public static class SiteList
{
    public static IReadOnlyList<string> Parse(string text) =>
        [.. text.Split([',', ';', ' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries).Select(TabRule.Clean).OfType<string>().Distinct()];

    public static bool Contains(string text, Uri address) => Parse(text).Any(p => new TabRule(p, "", "").Matches(address));
}

/// <summary>The rules of one profile, in alphabetical order.</summary>
public interface ITabRuleStore
{
    IReadOnlyList<TabRule> All { get; }
    event EventHandler? Changed;
    Task StartAsync();
    Task SetAsync(TabRule rule);
    Task DeleteAsync(string pattern);
}

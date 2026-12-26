using eWeb.Core;

namespace eWeb.UI.Shell;

/// <param name="Memory">Of every process that runs a part of the page. Pages of the same site can share one, so the numbers of several tabs do not add up.</param>
/// <param name="SharedWith">How many other pages use one of the same processes.</param>
public sealed record TabUse(long Memory, IReadOnlyList<int> Processes, int SharedWith)
{
    public string Text => $"About {Memory / 1048576.0:N0} MB, process {string.Join(", ", Processes)}" + (SharedWith > 0 ? $", shared with {SharedWith} other {(SharedWith == 1 ? "page" : "pages")}" : "");

    public static TabUse? Of(TabViewModel tab, IReadOnlyList<ProcessUse> processes)
    {
        if (tab.View is not { } view || processes.Where(p => p.Pages.Contains(view)).ToList() is not { Count: > 0 } own) return null;
        return new(own.Sum(p => p.Memory), [.. own.Select(p => p.Id)], own.SelectMany(p => p.Pages).Distinct().Count() - 1);
    }
}

/// <summary>What is worth knowing about a tab beyond its title.</summary>
public static class TabDetails
{
    public static IReadOnlyList<string> Describe(BrowserWindowViewModel window, TabViewModel tab, IReadOnlyList<ProcessUse> processes)
    {
        var facts = new List<string>();
        if (tab.Content == TabContent.Unloaded) facts.Add("Not loaded. Opens when you choose it.");
        if (tab.IsAsleep) facts.Add("Asleep to save power");
        if (tab.Capturing != CaptureDevices.None) facts.Add($"Using your {DescribeDevices(tab.Capturing)}");
        if (tab.UserAgent.Length > 0) facts.Add($"Identifies as {UserAgents.NameOf(tab.UserAgent)}");
        if (CountDuplicates(window, tab) is > 0 and var copies) facts.Add($"Also open in {copies} other {(copies == 1 ? "tab" : "tabs")}");
        if (TabUse.Of(tab, processes) is { } use) facts.Add(use.Text);
        return facts;
    }

    public static string DescribeDevices(CaptureDevices devices) => devices switch
    {
        CaptureDevices.Camera => "camera", CaptureDevices.Microphone => "microphone", _ => "camera and microphone",
    };

    /// <summary>How many other tabs of the profile show the same address.</summary>
    public static int CountDuplicates(BrowserWindowViewModel window, TabViewModel tab) =>
        tab.Address == TabViewModel.NewTabAddress ? 0
        : window.Shell.Windows.Where(w => w.Context == window.Context && w.IsPrivate == window.IsPrivate).SelectMany(w => w.AllTabs).Count(t => t != tab && t.Address == tab.Address);
}

/// <summary>Names a tab can give itself, for sites that treat browsers differently.</summary>
public sealed record UserAgents(string Name, string Text)
{
    public static IReadOnlyList<UserAgents> All { get; } =
    [
        new("Chrome on Windows", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36"),
        new("Firefox on Windows", "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:146.0) Gecko/20100101 Firefox/146.0"),
        new("Safari on a Mac", "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.6 Safari/605.1.15"),
        new("Chrome on Android", "Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Mobile Safari/537.36"),
        new("Safari on an iPhone", "Mozilla/5.0 (iPhone; CPU iPhone OS 18_6 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.6 Mobile/15E148 Safari/604.1"),
    ];

    public static string NameOf(string text) => All.FirstOrDefault(a => a.Text == text)?.Name ?? "another browser";

    /// <summary>What can be sent in a request header.</summary>
    public static bool IsValid(string text) => text.Length is > 0 and <= 512 && text.All(c => c is >= ' ' and <= '~');
}

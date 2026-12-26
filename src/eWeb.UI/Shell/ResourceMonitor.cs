using System.ComponentModel;
using System.Diagnostics;
using eWeb.Core;

namespace eWeb.UI.Shell;

/// <param name="Processor">From 0 to 1 of all cores together. Null when the process was not there at the measurement before.</param>
/// <param name="Graphics">From 0 to 1. Null when Windows cannot tell.</param>
public sealed record ProcessReading(ProcessUse Process, double? Processor, double? Graphics);

public sealed record ResourceReading(DateTime Time, IReadOnlyList<ProcessReading> Processes)
{
    public double Processor => Math.Min(1, Processes.Sum(p => p.Processor ?? 0));
    public long Memory => Processes.Sum(p => p.Process.Memory);
    public double? Graphics => Processes.Any(p => p.Graphics is not null) ? Math.Min(1, Processes.Sum(p => p.Graphics ?? 0)) : null;
}

/// <param name="Received">Bytes that pages received from the network since eWeb started.</param>
public sealed record ResourceSample(DateTime Time, double Processor, long Memory, long Received);

/// <summary>Measures eWeb and every process of the engine, and remembers the last hour.</summary>
public sealed class ResourceMonitor(IBrowserEngine engine)
{
    /// <summary>The kind of the process that draws the windows. It is not part of the engine.</summary>
    public const string OwnKind = "eWeb";

    public static readonly TimeSpan Memory = TimeSpan.FromHours(1);
    private static readonly TimeSpan ShortestTime = TimeSpan.FromMilliseconds(500);

    private static readonly Lazy<GraphicsUse> Graphics = new(() => new GraphicsUse());
    private readonly List<ResourceSample> _history = [];
    private Dictionary<int, TimeSpan> _times = [];
    private long _measured;
    private Task<ResourceReading>? _running;

    public IReadOnlyList<ResourceSample> History => _history;

    public ResourceReading? Last { get; private set; }

    /// <summary>Measures now. Questions that come at the same time, or right after each other, share one answer.</summary>
    public Task<ResourceReading> MeasureAsync()
    {
        if (_running is { IsCompleted: false }) return _running;
        if (Last is { } last && Stopwatch.GetElapsedTime(_measured) < ShortestTime) return Task.FromResult(last);
        return _running = RunAsync();
    }

    private async Task<ResourceReading> RunAsync()
    {
        var processes = await engine.GetProcessesAsync();
        var (before, then) = (_times, _measured);
        var (times, now, readings) = await Task.Run(() => Measure(processes, before, then));
        (_times, _measured) = (times, now);
        Last = new ResourceReading(DateTime.UtcNow, readings);
        _history.RemoveAll(s => s.Time < Last.Time - Memory);
        // The first measurement has nothing to compare with.
        if (then != 0) _history.Add(new ResourceSample(Last.Time, Last.Processor, Last.Memory, engine.Usage.Bytes));
        return Last;
    }

    private static (Dictionary<int, TimeSpan>, long, IReadOnlyList<ProcessReading>) Measure(IReadOnlyList<ProcessUse> processes, Dictionary<int, TimeSpan> before, long then)
    {
        var graphics = Graphics.Value.Measure();
        using var own = Process.GetCurrentProcess();
        var times = new Dictionary<int, TimeSpan>();
        var now = Stopwatch.GetTimestamp();
        var elapsed = Stopwatch.GetElapsedTime(then, now) * Environment.ProcessorCount;
        var readings = new List<ProcessReading>();
        foreach (var process in processes.Prepend(new ProcessUse(own.Id, OwnKind, own.PrivateMemorySize64, [])))
        {
            double? share = null;
            if (GetTime(process.Id) is { } time)
            {
                times[process.Id] = time;
                // A smaller number means that Windows gave the number of an ended process to a new one.
                if (then != 0 && before.TryGetValue(process.Id, out var last) && time >= last) share = Math.Clamp((time - last) / elapsed, 0, 1);
            }
            readings.Add(new ProcessReading(process, share, graphics is null ? null : graphics.GetValueOrDefault(process.Id)));
        }
        return (times, now, readings);
    }

    private static TimeSpan? GetTime(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return process.TotalProcessorTime;
        }
        // It can end at any moment.
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { return null; }
    }
}

/// <summary>Decides when eWeb holds back, to spare the battery or the memory of the PC.</summary>
public static class ResourceCare
{
    private const int MinutesToSleepWhileSaving = 5;
    private const int MinutesToSleepInLowMemory = 3;

    public static bool IsOnBattery => System.Windows.SystemParameters.PowerLineStatus == System.Windows.PowerLineStatus.Offline;

    public static bool IsSavingEnergy(ISettingsService settings, bool? isOnBattery = null) => settings.Get(BrowserSettings.EnergySaver) switch
    {
        EnergySaverMode.Always => true,
        EnergySaverMode.OnBattery => isOnBattery ?? IsOnBattery,
        _ => false,
    };

    /// <returns>After how many minutes a tab falls asleep, or 0 for never.</returns>
    public static int GetSleepMinutes(ISettingsService settings, bool isSaving)
    {
        var minutes = settings.Get(BrowserSettings.SleepMinutes);
        if (minutes <= 0) return 0;
        if (settings.Get(BrowserSettings.LowMemoryMode)) minutes = Math.Min(minutes, MinutesToSleepInLowMemory);
        if (isSaving) minutes = Math.Min(minutes, MinutesToSleepWhileSaving);
        return minutes;
    }

    /// <summary>Unloads the tab that nobody has looked at for the longest time, if the PC runs short of memory.</summary>
    /// <remarks>One at a time, because Windows needs a moment until the freed memory shows.</remarks>
    /// <param name="memory">How much of the memory of the PC is used, from 0 to 1.</param>
    public static TabViewModel? RelieveMemory(IEnumerable<BrowserWindowViewModel> windows, double memory)
    {
        var tab = windows.Where(w => w.Context.Settings.Get(BrowserSettings.MemorySaver) == MemorySaverMode.Unload && memory * 100 >= w.Context.Settings.Get(BrowserSettings.MemoryLimit))
            .SelectMany(w => w.AllTabs.Where(w.CanRest)).MinBy(t => t.LastActive);
        tab?.Unload();
        return tab;
    }
}
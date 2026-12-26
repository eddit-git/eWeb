using System.Globalization;
using System.Runtime.InteropServices;

namespace eWeb.UI.Shell;

/// <summary>Reads how busy each process keeps the graphics card, from the same counters as the Task Manager of Windows.</summary>
internal sealed partial class GraphicsUse
{
    private const uint MoreData = 0x800007D2, AsDouble = 0x200;

    private readonly nint _counter, _query;

    /// <summary>The counters live until the program ends, like the object.</summary>
    public GraphicsUse()
    {
        if (PdhOpenQueryW(0, 0, out _query) != 0) _query = 0;
        else if (PdhAddEnglishCounterW(_query, @"\GPU Engine(*)\Utilization Percentage", 0, out _counter) != 0) _counter = 0;
    }

    /// <summary>From 0 to 1 for each process, since the measurement before.</summary>
    /// <returns>Null for the first question, or if Windows has no such counters, as on old graphics cards.</returns>
    public IReadOnlyDictionary<int, double>? Measure()
    {
        if (_counter == 0 || PdhCollectQueryData(_query) != 0) return null;
        uint size = 0;
        if (PdhGetFormattedCounterArrayW(_counter, AsDouble, ref size, out _, 0) != MoreData) return null;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(_counter, AsDouble, ref size, out var count, buffer) != 0) return null;
            var items = new List<(string, double)>();
            for (var i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<Item>(buffer + i * Marshal.SizeOf<Item>());
                if (item.Status is 0 or 1 && Marshal.PtrToStringUni(item.Name) is { } name) items.Add((name, item.Value));
            }
            return Combine(items);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    /// <summary>A card has several parts that work at the same time. Like in Windows, the busiest one counts.</summary>
    /// <param name="items">Names such as pid_1234_luid_0x00000000_0x0000D3AC_phys_0_eng_3_engtype_VideoDecode, with a percentage.</param>
    internal static IReadOnlyDictionary<int, double> Combine(IEnumerable<(string Name, double Percent)> items) =>
        items.Select(i => (Parts: i.Name.Split('_', 3), i.Percent))
            .Where(i => i.Parts is ["pid", _, _])
            .Select(i => (Id: int.TryParse(i.Parts[1], CultureInfo.InvariantCulture, out var id) ? id : -1, Part: i.Parts[2], i.Percent))
            .GroupBy(i => i.Id)
            .ToDictionary(g => g.Key, g => Math.Clamp(g.GroupBy(i => i.Part).Max(p => p.Sum(i => i.Percent)) / 100, 0, 1));

    [StructLayout(LayoutKind.Sequential)]
    private struct Item
    {
        public nint Name;
        public uint Status;
        public double Value;
    }

    [LibraryImport("pdh.dll")]
    private static partial uint PdhOpenQueryW(nint source, nint data, out nint query);

    [LibraryImport("pdh.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PdhAddEnglishCounterW(nint query, string path, nint data, out nint counter);

    [LibraryImport("pdh.dll")]
    private static partial uint PdhCollectQueryData(nint query);

    [LibraryImport("pdh.dll")]
    private static partial uint PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint size, out uint count, nint items);
}
using System.Runtime.InteropServices;

namespace eWeb.UI.Shell;

/// <param name="Processor">From 0 to 1, since the measurement before.</param>
public sealed record LoadReading(double Processor, long UsedMemory, long TotalMemory)
{
    public double Memory => TotalMemory > 0 ? (double)UsedMemory / TotalMemory : 0;
}

/// <summary>Asks Windows how busy the whole PC is.</summary>
public sealed partial class SystemLoad
{
    private (long Idle, long Total)? _before;

    /// <returns>From 0 to 1, or null if Windows gives no answer.</returns>
    public static double? MeasureMemory()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref status) ? 1 - (double)status.AvailablePhysical / status.TotalPhysical : null;
    }

    /// <returns>Null for the first question, because the use of the processor is a difference, or if Windows gives no answer.</returns>
    public LoadReading? Measure()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (!GetSystemTimes(out var idle, out var kernel, out var user) || !GlobalMemoryStatusEx(ref status)) return null;
        // The time of the kernel includes the idle time.
        var now = (Idle: idle, Total: kernel + user);
        var before = _before;
        _before = now;
        if (before is not { } last || now.Total <= last.Total) return null;
        return new LoadReading(Math.Clamp(1 - (double)(now.Idle - last.Idle) / (now.Total - last.Total), 0, 1), (long)(status.TotalPhysical - status.AvailablePhysical), (long)status.TotalPhysical);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemTimes(out long idle, out long kernel, out long user);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
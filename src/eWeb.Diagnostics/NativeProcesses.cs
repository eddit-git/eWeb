using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace eWeb.Diagnostics;

/// <summary>Read-only Win32 queries about eWeb's own child processes.</summary>
internal static class NativeProcesses
{
    private const uint SnapProcess = 0x2;
    private const uint QueryLimitedInformation = 0x1000;
    private const uint SetQuota = 0x0100;
    private const uint TokenQuery = 0x8;
    private const int TokenIntegrityLevel = 25;
    private const int ProcessCommandLineInformation = 60;

    /// <summary>Finds processes named <paramref name="executable"/> that descend from <paramref name="rootId"/> through processes of the same name.</summary>
    public static IReadOnlyList<int> GetDescendants(int rootId, string executable)
    {
        var candidates = new List<(int Id, int ParentId)>();
        using (var snapshot = CreateToolhelp32Snapshot(SnapProcess, 0))
        {
            if (snapshot.IsInvalid) throw new Win32Exception();
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            for (var more = Process32First(snapshot, ref entry); more; more = Process32Next(snapshot, ref entry))
                if (entry.ExeFile.Equals(executable, StringComparison.OrdinalIgnoreCase))
                    candidates.Add(((int)entry.ProcessId, (int)entry.ParentProcessId));
        }

        var found = new List<int>();
        var parents = new Queue<int>([rootId]);
        while (parents.TryDequeue(out var parent))
            foreach (var (id, _) in candidates.Where(c => c.ParentId == parent && !found.Contains(c.Id)))
            {
                found.Add(id);
                parents.Enqueue(id);
            }
        return found;
    }

    /// <returns>The command line, or null if the process has exited or cannot be opened.</returns>
    public static string? GetCommandLine(int processId)
    {
        using var process = OpenProcess(QueryLimitedInformation, false, (uint)processId);
        if (process.IsInvalid) return null;
        _ = NtQueryInformationProcess(process, ProcessCommandLineInformation, 0, 0, out var size);
        if (size <= 0) return null;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (NtQueryInformationProcess(process, ProcessCommandLineInformation, buffer, size, out _) < 0) return null;
            // UNICODE_STRING: byte length at offset 0, then an aligned pointer to the characters.
            return Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, IntPtr.Size), (ushort)Marshal.ReadInt16(buffer) / 2);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    /// <returns>The integrity RID, or null if the process has exited or cannot be opened.</returns>
    public static int? GetIntegrityLevel(int processId)
    {
        using var process = OpenProcess(QueryLimitedInformation, false, (uint)processId);
        if (process.IsInvalid || !OpenProcessToken(process, TokenQuery, out var token)) return null;
        using (token)
        {
            _ = GetTokenInformation(token, TokenIntegrityLevel, 0, 0, out var size);
            if (size <= 0) return null;
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, size, out _)) return null;
                var sid = Marshal.ReadIntPtr(buffer);
                var count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
                return Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1)));
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }

    /// <summary>Asks Windows to trim the working set of the given process.</summary>
    public static bool TrimWorkingSet(int processId)
    {
        using var process = OpenProcess(QueryLimitedInformation | SetQuota, false, (uint)processId);
        return !process.IsInvalid && SetProcessWorkingSetSizeEx(process, -1, -1, 0);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, ProcessId;
        public nint DefaultHeapId;
        public uint ModuleId, Threads, ParentProcessId;
        public int BasePriority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32First(SafeFileHandle snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32Next(SafeFileHandle snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSizeEx(SafeProcessHandle process, nint minimumWorkingSetSize, nint maximumWorkingSetSize, uint flags);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(SafeProcessHandle process, int infoClass, nint buffer, int size, out int returned);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int infoClass, nint buffer, int size, out int returned);

    [DllImport("advapi32.dll")]
    private static extern nint GetSidSubAuthorityCount(nint sid);

    [DllImport("advapi32.dll")]
    private static extern nint GetSidSubAuthority(nint sid, uint index);
}

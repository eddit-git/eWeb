using System.IO.Compression;
using eWeb.Core;
using eWeb.Security;

namespace eWeb.Diagnostics;

/// <param name="logs">The folder with the logs, or null where none are written.</param>
public sealed class DiagnosticsService(string? logs = null) : IDiagnosticsService
{
    private const string EngineExecutable = "msedgewebview2.exe";
    private const int MediumIntegrity = 0x2000;

    public IReadOnlyList<EngineProcess> GetEngineProcesses() =>
        [.. NativeProcesses.GetDescendants(Environment.ProcessId, EngineExecutable)
            .Select(id => (id, commandLine: NativeProcesses.GetCommandLine(id)))
            .Where(p => p.commandLine is not null)
            .Select(p => new EngineProcess(p.id, GetProcessType(p.commandLine!), p.commandLine!, NativeProcesses.GetIntegrityLevel(p.id)))];

    public SandboxStatus GetRendererSandboxStatus() => Evaluate(GetEngineProcesses());

    public int TrimMemory(bool includeEngine = true)
    {
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        var trimmed = NativeProcesses.TrimWorkingSet(Environment.ProcessId) ? 1 : 0;
        if (!includeEngine) return trimmed;
        foreach (var id in NativeProcesses.GetDescendants(Environment.ProcessId, EngineExecutable))
            if (NativeProcesses.TrimWorkingSet(id)) trimmed++;
        return trimmed;
    }

    public Task SaveReportAsync(string path, string summary) => Task.Run(() =>
    {
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var archive = new ZipArchive(file, ZipArchiveMode.Create);
        Add("summary.txt", summary);
        if (logs is null || !Directory.Exists(logs)) return;
        foreach (var log in Directory.EnumerateFiles(logs, "*.json"))
        {
            // eWeb is still writing the newest one.
            using var reader = new StreamReader(new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            Add("logs/" + Path.GetFileName(log), reader.ReadToEnd());
        }

        void Add(string name, string text)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(LogRedactor.Text(text));
        }
    });

    /// <summary>
    /// Chromium's Windows sandbox runs renderers far below the integrity level of a normal user process.
    /// A renderer at medium integrity or above therefore has no effective sandbox.
    /// </summary>
    public static SandboxStatus Evaluate(IEnumerable<EngineProcess> processes)
    {
        var levels = processes.Where(p => p.Type == "renderer").Select(p => p.IntegrityLevel).ToList();
        if (levels.Any(l => l >= MediumIntegrity)) return SandboxStatus.Inactive;
        return levels.Count == 0 || levels.Contains(null) ? SandboxStatus.Unknown : SandboxStatus.Active;
    }

    /// <summary>Chromium labels every process except the main one with <c>--type=</c>.</summary>
    public static string GetProcessType(string commandLine)
    {
        const string marker = "--type=";
        var start = commandLine.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0) return "browser";
        var value = commandLine[(start + marker.Length)..];
        var end = value.IndexOfAny([' ', '"']);
        return end < 0 ? value : value[..end];
    }
}

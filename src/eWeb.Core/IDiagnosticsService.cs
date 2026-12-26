namespace eWeb.Core;

public enum SandboxStatus
{
    /// <summary>No renderer process exists yet, or it could not be inspected.</summary>
    Unknown,
    Active,
    Inactive,
}

/// <param name="IntegrityLevel">Windows integrity RID (0x2000 is a normal user process), or null if unreadable.</param>
public sealed record EngineProcess(int ProcessId, string Type, string CommandLine, int? IntegrityLevel);

public interface IDiagnosticsService
{
    /// <summary>Inspects the live engine processes started by this eWeb process.</summary>
    IReadOnlyList<EngineProcess> GetEngineProcesses();

    /// <summary>Measured from running renderer processes, never assumed from configuration.</summary>
    SandboxStatus GetRendererSandboxStatus();

    /// <summary>Writes a ZIP with a summary and the logs, without addresses, names and folders of the user.</summary>
    Task SaveReportAsync(string path, string summary);

    /// <summary>Compacts managed memory and trims working sets of eWeb and optionally its engine processes. Returns the number of trimmed processes.</summary>
    int TrimMemory(bool includeEngine = true) => 0;
}

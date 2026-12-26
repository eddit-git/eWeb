namespace eWeb.Core;

/// <summary>Every location eWeb writes to, derived from one root so a test or portable run is fully redirected.</summary>
public sealed class AppPaths
{
    public AppPaths(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    }

    public string Root { get; }
    public string Logs => Path.Combine(Root, "Logs");
    public string Profiles => Path.Combine(Root, "Profiles");
    public string Filters => Path.Combine(Root, "Filters");
    public string ProfileList => Path.Combine(Root, "profiles.json");

    public static AppPaths Default { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "eWeb"));

    public ProfilePaths ForProfile(string profileId) => new(Path.Combine(Profiles, profileId));

    public string Updates => Path.Combine(Root, "Updates");

    /// <summary>A file with this name beside the program keeps the data there too.</summary>
    public const string PortableMark = "portable.txt";

    /// <summary>Honours <c>--data-dir &lt;path&gt;</c>, then a portable copy; otherwise uses the per-user default.</summary>
    /// <param name="programFolder">Where this eWeb is, or null to ignore it.</param>
    public static AppPaths FromArguments(IReadOnlyList<string> args, string? programFolder = null)
    {
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] != "--data-dir") continue;
            if (i + 1 >= args.Count) throw new ArgumentException("--data-dir requires a path.");
            return new AppPaths(args[i + 1]);
        }
        return programFolder is not null && File.Exists(Path.Combine(programFolder, PortableMark)) ? new AppPaths(Path.Combine(programFolder, "Data")) : Default;
    }
}

/// <summary>The storage boundary of one browser profile. Nothing in here is shared with another profile.</summary>
public sealed record ProfilePaths(string Root)
{
    public string Database => Path.Combine(Root, "profile.db");

    /// <summary>Chromium-owned data. eWeb only changes a few of its preferences here, before it starts.</summary>
    public string Engine => Path.Combine(Root, "Engine");

    /// <summary>There while the engine runs with experiments that have not proven yet that they work.</summary>
    public string ExperimentMark => Path.Combine(Root, "experiments-starting");

    public string Backups => Path.Combine(Root, "Backups");

    /// <summary>A backup that was opened, and is put in place at the next start if the user wants it.</summary>
    public string Restore => Path.Combine(Root, "Restore");

    /// <summary>What Chromium wrote down about its connections, if the user asked for it.</summary>
    public string NetworkLog => Path.Combine(Root, "network-log.json");
}

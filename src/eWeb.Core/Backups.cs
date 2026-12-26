namespace eWeb.Core;

/// <summary>What a backup can hold. Each part is restored as a whole.</summary>
[Flags]
public enum BackupParts
{
    None = 0,

    /// <summary>Also themes, window layout, start page, shortcuts, search engines and rules for tab groups.</summary>
    Settings = 1,

    /// <summary>Filter lists, own rules, permissions, cookie rules and the looks of single sites.</summary>
    Sites = 2,

    /// <summary>With the reading list.</summary>
    Bookmarks = 4,

    /// <summary>With open tabs, saved sessions and tab collections.</summary>
    Workspaces = 8,

    /// <summary>With the list of downloads and the counters of eWeb Shield.</summary>
    History = 16,
    Notes = 32,

    /// <summary>Passwords, addresses and payment cards.</summary>
    Vault = 64,

    All = Settings | Sites | Bookmarks | Workspaces | History | Notes | Vault,
}

public enum BackupKind
{
    Manual,
    Automatic,

    /// <summary>Made right before something was restored.</summary>
    Safety,
}

public enum BackupSchedule { Off, Daily, Weekly }

/// <param name="Path">Where the file is.</param>
/// <param name="ProfileId">The profile it was made from.</param>
/// <param name="Version">The eWeb that made it.</param>
public sealed record BackupInfo(string Path, long Size, DateTimeOffset MadeAt, string ProfileId, string ProfileName, string Version, BackupParts Parts, BackupKind Kind, bool IsEncrypted);

/// <summary>A backup could not be made or used. The message is meant for the user.</summary>
public sealed class BackupException(string message, Exception? inner = null) : Exception(message, inner);
using Dapper;
using eWeb.Core;
using Microsoft.Data.Sqlite;

namespace eWeb.Storage;

/// <summary>Which tables belong to which part of a backup, and how they get from one database to another.</summary>
internal static class ProfileParts
{
    /// <summary>Its presence means that the database next to it is to be restored. Holds the chosen parts as a number.</summary>
    public const string Mark = "ready";

    private static readonly IReadOnlyList<(BackupParts Part, string[] Tables)> Tables =
    [
        (BackupParts.Settings, ["ApplicationSettings", "SearchEngines", "TabRules"]),
        (BackupParts.Sites, ["FilterSubscriptions", "CustomFilterRules", "WebsiteExceptions", "WebsitePermissions", "CookieRules", "SiteLooks"]),
        (BackupParts.Bookmarks, ["Bookmarks", "BookmarkTags", "ReadingList"]),
        (BackupParts.Workspaces, ["Workspaces", "Sessions"]),
        (BackupParts.History, ["HistoryEntries", "HistoryVisits", "DownloadEntries", "PrivacyStatistics", "SiteIcons"]),
        (BackupParts.Notes, ["Notes"]),
        (BackupParts.Vault, ["VaultKey", "PasswordEntries", "AutofillProfiles", "VaultExclusions"]),
        // Only useful for looking at what happened just now.
        (BackupParts.None, ["PrivacyEvents"]),
    ];

    /// <summary>What a file from elsewhere must not turn on. Each of these needs a decision on this PC.</summary>
    private static readonly string[] NeverRestored = [BrowserSettings.RemoteDebugging.Key, BrowserSettings.EngineFlags.Key, BrowserSettings.LogNextStart.Key];

    public static IEnumerable<string> AllTables => Tables.SelectMany(t => t.Tables);

    /// <summary>Deletes everything that does not belong to the given parts.</summary>
    public static void Reduce(SqliteConnection connection, BackupParts parts)
    {
        connection.Execute("PRAGMA foreign_keys = OFF");
        foreach (var table in Tables.Where(t => t.Part == BackupParts.None || !parts.HasFlag(t.Part)).SelectMany(t => t.Tables)) connection.Execute($"DELETE FROM {table}");
        // Describes the state of this run, not a choice.
        connection.Execute("DELETE FROM ApplicationSettings WHERE Key LIKE 'internal.%'");
    }

    public static int Count(SqliteConnection connection, BackupParts part) => connection.ExecuteScalar<int>(part switch
    {
        BackupParts.Settings => "SELECT (SELECT COUNT(*) FROM ApplicationSettings) + (SELECT COUNT(*) FROM SearchEngines) + (SELECT COUNT(*) FROM TabRules)",
        BackupParts.Sites => "SELECT (SELECT COUNT(*) FROM WebsiteExceptions) + (SELECT COUNT(*) FROM WebsitePermissions) + (SELECT COUNT(*) FROM CookieRules) + (SELECT COUNT(*) FROM SiteLooks) + (SELECT COUNT(*) FROM CustomFilterRules)",
        BackupParts.Bookmarks => "SELECT (SELECT COUNT(*) FROM Bookmarks WHERE IsFolder = 0) + (SELECT COUNT(*) FROM ReadingList)",
        BackupParts.Workspaces => "SELECT COUNT(*) FROM Workspaces",
        BackupParts.History => "SELECT COUNT(*) FROM HistoryEntries",
        BackupParts.Notes => "SELECT COUNT(*) FROM Notes",
        BackupParts.Vault => "SELECT (SELECT COUNT(*) FROM PasswordEntries) + (SELECT COUNT(*) FROM AutofillProfiles)",
        _ => throw new ArgumentOutOfRangeException(nameof(part)),
    });

    /// <summary>Whether the parts hold what eWeb relies on.</summary>
    public static bool IsComplete(SqliteConnection connection, BackupParts parts) =>
        (!parts.HasFlag(BackupParts.Bookmarks) || connection.ExecuteScalar<int>("SELECT COUNT(*) FROM Bookmarks WHERE Id IN (1, 2) AND ParentId IS NULL AND IsFolder = 1") == 2)
        && (!parts.HasFlag(BackupParts.Workspaces) || connection.ExecuteScalar<int>("SELECT COUNT(*) FROM Workspaces") > 0);

    /// <summary>Replaces the given parts with those of another database of the same version. Either all of it happens or nothing.</summary>
    public static void Replace(SqliteConnection connection, string source, BackupParts parts)
    {
        connection.Execute("PRAGMA foreign_keys = OFF");
        connection.Execute("ATTACH DATABASE @source AS Backup", new { source });
        try
        {
            using var transaction = connection.BeginTransaction();
            foreach (var table in Tables.Where(t => t.Part != BackupParts.None && parts.HasFlag(t.Part)).SelectMany(t => t.Tables))
            {
                var columns = string.Join(", ", connection.Query<string>("SELECT name FROM pragma_table_info(@table)", new { table }).Select(c => $"\"{c}\""));
                var filter = table == "ApplicationSettings" ? " WHERE Key NOT LIKE 'internal.%' AND Key NOT IN @NeverRestored" : "";
                connection.Execute($"DELETE FROM main.{table}{(table == "ApplicationSettings" ? " WHERE Key NOT LIKE 'internal.%'" : "")}");
                connection.Execute($"INSERT INTO main.{table} ({columns}) SELECT {columns} FROM Backup.{table}{filter}", new { NeverRestored });
            }
            // With only one of the two, the numbers of folders mean something else.
            if (parts.HasFlag(BackupParts.Bookmarks) != parts.HasFlag(BackupParts.Workspaces)) connection.Execute("UPDATE main.Workspaces SET BookmarkFolderId = NULL");
            if (connection.Query("PRAGMA main.foreign_key_check").Any()) throw new InvalidDataException("The backup refers to entries that it does not contain.");
            transaction.Commit();
        }
        finally { connection.Execute("DETACH DATABASE Backup"); }
    }
}
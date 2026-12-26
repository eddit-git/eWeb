using Dapper;
using Microsoft.Data.Sqlite;

namespace eWeb.Storage;

/// <summary>
/// Schema versions in order. Once a version has shipped it must never be edited: add a new one instead.
/// Times are Unix milliseconds in UTC.
/// </summary>
internal static class Migrations
{
    private static readonly string[] Versions =
    [
        // 1: settings, sessions, history, search engines
        """
        CREATE TABLE ApplicationSettings (
            Key TEXT PRIMARY KEY,
            Value TEXT NOT NULL
        ) WITHOUT ROWID;

        CREATE TABLE Sessions (
            Id INTEGER PRIMARY KEY,
            Kind INTEGER NOT NULL,
            Name TEXT NOT NULL,
            SavedAt INTEGER NOT NULL,
            State TEXT NOT NULL
        );
        CREATE UNIQUE INDEX IX_Sessions_Current ON Sessions (Kind) WHERE Kind = 0;

        CREATE TABLE HistoryEntries (
            Id INTEGER PRIMARY KEY,
            Address TEXT NOT NULL UNIQUE,
            Title TEXT NOT NULL,
            Host TEXT NOT NULL,
            VisitCount INTEGER NOT NULL,
            LastVisit INTEGER NOT NULL
        );
        CREATE INDEX IX_HistoryEntries_LastVisit ON HistoryEntries (LastVisit);
        CREATE INDEX IX_HistoryEntries_Host ON HistoryEntries (Host);

        CREATE TABLE SearchEngines (
            Id TEXT PRIMARY KEY,
            Name TEXT NOT NULL,
            Keyword TEXT NOT NULL UNIQUE COLLATE NOCASE,
            SearchUrl TEXT NOT NULL,
            SuggestUrl TEXT
        ) WITHOUT ROWID;
        """,

        // 2: eWeb Shield
        """
        CREATE TABLE FilterSubscriptions (
            Id TEXT PRIMARY KEY,
            IsEnabled INTEGER NOT NULL,
            IsCustom INTEGER NOT NULL,
            Name TEXT NOT NULL,
            Address TEXT NOT NULL
        ) WITHOUT ROWID;

        CREATE TABLE CustomFilterRules (
            Position INTEGER PRIMARY KEY,
            Rule TEXT NOT NULL
        );

        CREATE TABLE WebsiteExceptions (
            Host TEXT PRIMARY KEY,
            Level INTEGER NOT NULL
        ) WITHOUT ROWID;

        CREATE TABLE PrivacyEvents (
            Id INTEGER PRIMARY KEY,
            Time INTEGER NOT NULL,
            Site TEXT NOT NULL,
            Host TEXT NOT NULL,
            Category INTEGER NOT NULL,
            Kind INTEGER NOT NULL,
            Rule TEXT NOT NULL
        );
        CREATE INDEX IX_PrivacyEvents_Time ON PrivacyEvents (Time);

        CREATE TABLE PrivacyStatistics (
            Day TEXT NOT NULL,
            Site TEXT NOT NULL,
            Category INTEGER NOT NULL,
            Requests INTEGER NOT NULL,
            EstimatedBytes INTEGER NOT NULL,
            PRIMARY KEY (Day, Site, Category)
        ) WITHOUT ROWID;
        """,

        // 3: vault, site permissions, cookie rules. Data and KeyData are encrypted before they get here.
        """
        CREATE TABLE VaultKey (
            Id INTEGER PRIMARY KEY CHECK (Id = 1),
            KeyData BLOB NOT NULL,
            Salt BLOB,
            MemoryKilobytes INTEGER NOT NULL,
            Passes INTEGER NOT NULL
        );

        CREATE TABLE PasswordEntries (
            Id TEXT PRIMARY KEY,
            Data BLOB NOT NULL
        );

        CREATE TABLE AutofillProfiles (
            Id TEXT PRIMARY KEY,
            Kind INTEGER NOT NULL,
            Data BLOB NOT NULL
        );

        CREATE TABLE VaultExclusions (
            Origin TEXT PRIMARY KEY
        ) WITHOUT ROWID;

        -- An empty origin holds the general decision.
        CREATE TABLE WebsitePermissions (
            Origin TEXT NOT NULL,
            Kind INTEGER NOT NULL,
            Decision INTEGER NOT NULL,
            ChangedAt INTEGER NOT NULL,
            LastUsed INTEGER NOT NULL,
            PRIMARY KEY (Origin, Kind)
        ) WITHOUT ROWID;

        CREATE TABLE CookieRules (
            Site TEXT PRIMARY KEY,
            Rule INTEGER NOT NULL
        ) WITHOUT ROWID;
        """,

        // 4: single visits, downloads, bookmarks, reading list, site icons
        """
        CREATE TABLE HistoryVisits (
            Id INTEGER PRIMARY KEY,
            EntryId INTEGER NOT NULL REFERENCES HistoryEntries (Id) ON DELETE CASCADE,
            Time INTEGER NOT NULL
        );
        CREATE INDEX IX_HistoryVisits_Time ON HistoryVisits (Time);
        CREATE INDEX IX_HistoryVisits_Entry ON HistoryVisits (EntryId, Time);
        INSERT INTO HistoryVisits (EntryId, Time) SELECT Id, LastVisit FROM HistoryEntries;

        CREATE TABLE DownloadEntries (
            Id INTEGER PRIMARY KEY,
            Address TEXT NOT NULL,
            Page TEXT,
            Path TEXT NOT NULL,
            MimeType TEXT NOT NULL,
            State INTEGER NOT NULL,
            Received INTEGER NOT NULL,
            Total INTEGER,
            StartedAt INTEGER NOT NULL,
            EndedAt INTEGER,
            Problem TEXT NOT NULL
        );
        CREATE INDEX IX_DownloadEntries_StartedAt ON DownloadEntries (StartedAt);

        -- Folders and bookmarks share one order within their folder, so they share a table.
        CREATE TABLE Bookmarks (
            Id INTEGER PRIMARY KEY,
            ParentId INTEGER REFERENCES Bookmarks (Id) ON DELETE CASCADE,
            Position INTEGER NOT NULL,
            IsFolder INTEGER NOT NULL,
            Title TEXT NOT NULL,
            Address TEXT NOT NULL,
            Host TEXT NOT NULL,
            Description TEXT NOT NULL,
            IsFavorite INTEGER NOT NULL,
            AddedAt INTEGER NOT NULL,
            Icon BLOB,
            Health INTEGER NOT NULL,
            CheckedAt INTEGER
        );
        CREATE INDEX IX_Bookmarks_Parent ON Bookmarks (ParentId, Position);
        INSERT INTO Bookmarks (Id, ParentId, Position, IsFolder, Title, Address, Host, Description, IsFavorite, AddedAt, Health)
            VALUES (1, NULL, 0, 1, 'Bookmarks bar', '', '', '', 0, 0, 0), (2, NULL, 1, 1, 'Other bookmarks', '', '', '', 0, 0, 0);

        CREATE TABLE BookmarkTags (
            BookmarkId INTEGER NOT NULL REFERENCES Bookmarks (Id) ON DELETE CASCADE,
            Tag TEXT NOT NULL COLLATE NOCASE,
            PRIMARY KEY (BookmarkId, Tag)
        ) WITHOUT ROWID;

        CREATE TABLE ReadingList (
            Id INTEGER PRIMARY KEY,
            Address TEXT NOT NULL UNIQUE,
            Host TEXT NOT NULL,
            Title TEXT NOT NULL,
            Excerpt TEXT NOT NULL,
            Minutes INTEGER NOT NULL,
            AddedAt INTEGER NOT NULL,
            ReadAt INTEGER,
            Article TEXT
        );

        CREATE TABLE SiteIcons (
            Host TEXT PRIMARY KEY,
            Icon BLOB NOT NULL,
            SavedAt INTEGER NOT NULL
        );
        """,

        // 5: workspaces and rules for tab groups
        """
        CREATE TABLE Workspaces (
            Id INTEGER PRIMARY KEY,
            Position INTEGER NOT NULL,
            Name TEXT NOT NULL,
            Glyph TEXT NOT NULL,
            Color TEXT NOT NULL,
            BookmarkFolderId INTEGER REFERENCES Bookmarks (Id) ON DELETE SET NULL,
            SideSection TEXT NOT NULL,
            SideWidth REAL NOT NULL,
            State TEXT
        );
        INSERT INTO Workspaces (Id, Position, Name, Glyph, Color, SideSection, SideWidth) VALUES (1, 0, 'Personal', char(0xE77B), '#1E90FF', '', 290);

        CREATE TABLE TabRules (
            Pattern TEXT PRIMARY KEY,
            GroupName TEXT NOT NULL,
            Color TEXT NOT NULL
        );
        """,

        // 6: notes, and how single sites look
        """
        CREATE TABLE Notes (
            Id INTEGER PRIMARY KEY,
            Text TEXT NOT NULL,
            ChangedAt INTEGER NOT NULL
        );

        CREATE TABLE SiteLooks (
            Host TEXT PRIMARY KEY,
            IsDark INTEGER NOT NULL,
            Css TEXT NOT NULL
        );
        """,
    ];

    public static int Latest => Versions.Length;

    /// <exception cref="InvalidOperationException">The database was written by a newer eWeb.</exception>
    public static void Apply(SqliteConnection connection) => Apply(connection, Versions.Length);

    /// <param name="target">An older version, to test upgrades from it.</param>
    internal static void Apply(SqliteConnection connection, int target)
    {
        connection.Execute("CREATE TABLE IF NOT EXISTS SchemaMigrations (Version INTEGER PRIMARY KEY, AppliedAt INTEGER NOT NULL)");
        var current = connection.ExecuteScalar<int>("SELECT COALESCE(MAX(Version), 0) FROM SchemaMigrations");
        if (current > Versions.Length)
            throw new InvalidOperationException("This profile was last used by a newer version of eWeb. Update eWeb to open it.");

        for (var version = current + 1; version <= target; version++)
        {
            using var transaction = connection.BeginTransaction();
            connection.Execute(Versions[version - 1]);
            connection.Execute("INSERT INTO SchemaMigrations VALUES (@version, @now)", new { version, now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
            transaction.Commit();
        }
    }
}

using Microsoft.Data.Sqlite;

namespace StartupJobs.Core;

public sealed class AppDatabase
{
    private readonly string _connectionString;

    public AppDatabase(string? databasePath = null)
    {
        AppPaths.EnsureAppDataDirectory();
        _connectionString = $"Data Source={databasePath ?? AppPaths.DatabasePath}";
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);

        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS Companies (
                    Slug TEXT PRIMARY KEY,
                    IsFavorite INTEGER NOT NULL DEFAULT 0,
                    ProfileName TEXT,
                    ProfileDescription TEXT,
                    ProfileLogoUrl TEXT,
                    ProfileImagesJson TEXT,
                    ProfileFetchedAt TEXT
                );

                CREATE TABLE IF NOT EXISTS SearchRuns (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    KeywordsCsv TEXT NOT NULL,
                    RegexPattern TEXT NOT NULL,
                    RunAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS JobPostings (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    CompanySlug TEXT NOT NULL REFERENCES Companies(Slug) ON DELETE CASCADE,
                    SearchRunId INTEGER NOT NULL REFERENCES SearchRuns(Id) ON DELETE CASCADE,
                    SourceUrl TEXT NOT NULL UNIQUE,
                    SnapshotUrl TEXT NOT NULL,
                    PositionTitle TEXT,
                    MatchSnippet TEXT,
                    CapturedAt TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS IX_JobPostings_CompanySlug ON JobPostings(CompanySlug);
                CREATE INDEX IF NOT EXISTS IX_JobPostings_SearchRunId ON JobPostings(SearchRunId);

                CREATE TABLE IF NOT EXISTS CdxCache (
                    UrlPrefix TEXT PRIMARY KEY,
                    FetchedAt TEXT NOT NULL,
                    RawData TEXT NOT NULL
                );
                """;
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }

        // Migration path for DBs created before ProfileLogoUrl existed — CREATE TABLE IF NOT EXISTS
        // above is a no-op on an already-existing Companies table, so the column must be added here.
        await EnsureColumnAsync(connection, "Companies", "ProfileLogoUrl", "TEXT", cancellationToken);

        // Star (IsFavorite) is being replaced by a three-state like/dislike Rating. Old IsFavorite
        // rows are treated as "liked" — but only on the run that actually creates the column, so a
        // later explicit un-like isn't silently re-promoted back to Liked on next startup.
        bool ratingColumnAdded = await EnsureColumnAsync(
            connection, "Companies", "Rating", "INTEGER NOT NULL DEFAULT 0", cancellationToken);
        if (ratingColumnAdded)
        {
            await using var backfill = connection.CreateCommand();
            backfill.CommandText = "UPDATE Companies SET Rating = 1 WHERE IsFavorite = 1";
            await backfill.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async Task<bool> EnsureColumnAsync(
        SqliteConnection connection, string table, string column, string sqlType, CancellationToken cancellationToken)
    {
        bool exists = false;
        await using (var check = connection.CreateCommand())
        {
            check.CommandText = $"PRAGMA table_info({table})";
            await using var reader = await check.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                {
                    exists = true;
                    break;
                }
            }
        }

        if (exists)
            return false;

        await using var alter = connection.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {sqlType}";
        await alter.ExecuteNonQueryAsync(cancellationToken);
        return true;
    }

    public async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken = default)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000; PRAGMA journal_mode = WAL;";
        await pragma.ExecuteNonQueryAsync(cancellationToken);

        return connection;
    }
}

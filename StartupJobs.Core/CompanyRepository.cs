using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StartupJobs.Core;

public sealed record CompanyRecord(string Slug, CompanyRating Rating, string? ProfileName, string? ProfileLogoUrl);

public sealed record CompanyProfileRecord(string? Name, string? Description, string? LogoUrl, IReadOnlyList<string> ImageUrls, DateTimeOffset FetchedAt);

public sealed record JobPostingRecord(string PositionTitle, DateTimeOffset FirstSeenAt);

public sealed record SearchRunRecord(int Id, string KeywordsCsv, string RegexPattern, DateTimeOffset RunAt);

public sealed class CompanyRepository
{
    private readonly AppDatabase _db;

    public CompanyRepository(AppDatabase db) => _db = db;

    public async Task<int> CreateSearchRunAsync(
        string keywordsCsv, string regexPattern, CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO SearchRuns (KeywordsCsv, RegexPattern, RunAt) VALUES ($keywords, $pattern, $runAt);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$keywords", keywordsCsv);
        cmd.Parameters.AddWithValue("$pattern", regexPattern);
        cmd.Parameters.AddWithValue("$runAt", DateTimeOffset.UtcNow.ToString("O"));
        return (int)(long)(await cmd.ExecuteScalarAsync(cancellationToken))!;
    }

    public async Task RecordJobPostingAsync(
        int searchRunId, CompanyMatch match, CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var tx = connection.BeginTransaction();

        await using (var upsertCompany = connection.CreateCommand())
        {
            upsertCompany.Transaction = tx;
            // Seed name/logo from the quick company-card read on the posting page (fast, no extra
            // page load) so the sidebar/detail header show something immediately. COALESCE on
            // conflict means a later full profile fetch (which has better data) always wins and this
            // never clobbers it.
            upsertCompany.CommandText = """
                INSERT INTO Companies (Slug, Rating, ProfileName, ProfileLogoUrl) VALUES ($slug, 0, $name, $logo)
                ON CONFLICT(Slug) DO UPDATE SET
                    ProfileName = COALESCE(Companies.ProfileName, excluded.ProfileName),
                    ProfileLogoUrl = COALESCE(Companies.ProfileLogoUrl, excluded.ProfileLogoUrl)
                """;
            upsertCompany.Parameters.AddWithValue("$slug", match.Slug);
            upsertCompany.Parameters.AddWithValue("$name", (object?)match.CompanyName ?? DBNull.Value);
            upsertCompany.Parameters.AddWithValue("$logo", (object?)match.LogoUrl ?? DBNull.Value);
            await upsertCompany.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var upsertPosting = connection.CreateCommand())
        {
            upsertPosting.Transaction = tx;
            upsertPosting.CommandText = """
                INSERT INTO JobPostings (CompanySlug, SearchRunId, SourceUrl, SnapshotUrl, PositionTitle, MatchSnippet, CapturedAt)
                VALUES ($slug, $runId, $sourceUrl, $snapshotUrl, $title, $snippet, $capturedAt)
                ON CONFLICT(SourceUrl) DO UPDATE SET
                    SearchRunId = excluded.SearchRunId,
                    SnapshotUrl = excluded.SnapshotUrl,
                    PositionTitle = excluded.PositionTitle,
                    MatchSnippet = excluded.MatchSnippet,
                    CapturedAt = excluded.CapturedAt
                """;
            upsertPosting.Parameters.AddWithValue("$slug", match.Slug);
            upsertPosting.Parameters.AddWithValue("$runId", searchRunId);
            upsertPosting.Parameters.AddWithValue("$sourceUrl", match.SourceUrl);
            upsertPosting.Parameters.AddWithValue("$snapshotUrl", match.SnapshotUrl);
            upsertPosting.Parameters.AddWithValue("$title", (object?)match.PositionTitle ?? DBNull.Value);
            upsertPosting.Parameters.AddWithValue("$snippet", (object?)match.MatchSnippet ?? DBNull.Value);
            upsertPosting.Parameters.AddWithValue("$capturedAt", match.CapturedAt.ToString("O"));
            await upsertPosting.ExecuteNonQueryAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
    }

    /// All postings already scraped in a previous run, keyed by SourceUrl -> owning company slug.
    /// Lets the scanner skip re-fetching pages it has already downloaded, regardless of which search
    /// run originally found them.
    public async Task<IReadOnlyDictionary<string, string>> GetKnownPostingSlugsAsync(
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT SourceUrl, CompanySlug FROM JobPostings";
        var results = new Dictionary<string, string>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            results[reader.GetString(0)] = reader.GetString(1);
        return results;
    }

    /// Re-attaches already-known postings to the current search run so they still show up as part of
    /// "last search's results" without having to be re-scraped.
    public async Task ReassignSearchRunAsync(
        IEnumerable<string> sourceUrls, int searchRunId, CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var tx = connection.BeginTransaction();
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE JobPostings SET SearchRunId = $runId WHERE SourceUrl = $url";
        var urlParam = cmd.CreateParameter();
        urlParam.ParameterName = "$url";
        cmd.Parameters.Add(urlParam);
        cmd.Parameters.AddWithValue("$runId", searchRunId);

        foreach (string url in sourceUrls)
        {
            urlParam.Value = url;
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
    }

    public async Task SetRatingAsync(
        string slug, CompanyRating rating, CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "UPDATE Companies SET Rating = $rating WHERE Slug = $slug";
        cmd.Parameters.AddWithValue("$rating", (int)rating);
        cmd.Parameters.AddWithValue("$slug", slug);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<SearchRunRecord?> GetLastSearchRunAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Id, KeywordsCsv, RegexPattern, RunAt FROM SearchRuns ORDER BY Id DESC LIMIT 1";
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            return null;

        return new SearchRunRecord(
            reader.GetInt32(0), reader.GetString(1), reader.GetString(2), DateTimeOffset.Parse(reader.GetString(3)));
    }

    public async Task<IReadOnlyList<CompanyRecord>> GetCompaniesForSearchRunAsync(
        int searchRunId, CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT DISTINCT c.Slug, c.Rating, c.ProfileName, c.ProfileLogoUrl
            FROM Companies c
            JOIN JobPostings j ON j.CompanySlug = c.Slug
            WHERE j.SearchRunId = $runId
            ORDER BY c.Slug
            """;
        cmd.Parameters.AddWithValue("$runId", searchRunId);
        return await ReadCompaniesAsync(cmd, cancellationToken);
    }

    public async Task<CompanyRecord?> GetCompanyAsync(string slug, CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Slug, Rating, ProfileName, ProfileLogoUrl FROM Companies WHERE Slug = $slug";
        cmd.Parameters.AddWithValue("$slug", slug);
        var list = await ReadCompaniesAsync(cmd, cancellationToken);
        return list.Count > 0 ? list[0] : null;
    }

    public async Task<IReadOnlyList<CompanyRecord>> GetLikedAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT Slug, Rating, ProfileName, ProfileLogoUrl FROM Companies
            WHERE Rating = 1 ORDER BY Slug
            """;
        return await ReadCompaniesAsync(cmd, cancellationToken);
    }

    /// Companies to show on app launch, before any re-scrape: last search's results plus all liked
    /// companies (a liked company from an older search must still show up, even if a newer search
    /// superseded it).
    public async Task<IReadOnlyList<CompanyRecord>> GetStartupCompaniesAsync(CancellationToken cancellationToken = default)
    {
        var merged = new Dictionary<string, CompanyRecord>(StringComparer.OrdinalIgnoreCase);

        var lastRun = await GetLastSearchRunAsync(cancellationToken);
        if (lastRun is not null)
            foreach (var company in await GetCompaniesForSearchRunAsync(lastRun.Id, cancellationToken))
                merged[company.Slug] = company;

        foreach (var company in await GetLikedAsync(cancellationToken))
            merged[company.Slug] = company;

        return merged.Values.OrderBy(c => c.Slug).ToList();
    }

    public async Task<IReadOnlyList<JobPostingRecord>> GetJobPostingsForCompanyAsync(
        string slug, CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        // One row per distinct position name — the same title can appear across multiple archived
        // URLs/re-postings, and only the earliest sighting per name is meaningful to show.
        cmd.CommandText = """
            SELECT PositionTitle, MIN(CapturedAt) AS FirstSeenAt
            FROM JobPostings
            WHERE CompanySlug = $slug AND PositionTitle IS NOT NULL AND TRIM(PositionTitle) != ''
            GROUP BY PositionTitle
            ORDER BY FirstSeenAt DESC
            """;
        cmd.Parameters.AddWithValue("$slug", slug);

        var results = new List<JobPostingRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            results.Add(new JobPostingRecord(reader.GetString(0), DateTimeOffset.Parse(reader.GetString(1))));
        return results;
    }

    public async Task<CompanyProfileRecord?> GetCompanyProfileAsync(
        string slug, CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT ProfileName, ProfileDescription, ProfileLogoUrl, ProfileImagesJson, ProfileFetchedAt
            FROM Companies WHERE Slug = $slug
            """;
        cmd.Parameters.AddWithValue("$slug", slug);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken) || reader.IsDBNull(4))
            return null;

        var images = reader.IsDBNull(3)
            ? []
            : JsonSerializer.Deserialize<List<string>>(reader.GetString(3)) ?? [];

        return new CompanyProfileRecord(
            reader.IsDBNull(0) ? null : reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            images,
            DateTimeOffset.Parse(reader.GetString(4)));
    }

    public async Task SaveCompanyProfileAsync(
        string slug, CompanyProfile profile, CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE Companies
            SET ProfileName = $name, ProfileDescription = $description, ProfileLogoUrl = $logo, ProfileImagesJson = $images, ProfileFetchedAt = $fetchedAt
            WHERE Slug = $slug
            """;
        cmd.Parameters.AddWithValue("$name", (object?)profile.Name ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$description", (object?)profile.Description ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$logo", (object?)profile.LogoUrl ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$images", JsonSerializer.Serialize(profile.ImageUrls));
        cmd.Parameters.AddWithValue("$fetchedAt", DateTimeOffset.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValue("$slug", slug);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<IReadOnlyList<CompanyRecord>> ReadCompaniesAsync(
        SqliteCommand cmd, CancellationToken cancellationToken)
    {
        var results = new List<CompanyRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            results.Add(new CompanyRecord(
                reader.GetString(0),
                (CompanyRating)reader.GetInt32(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3)));
        return results;
    }
}

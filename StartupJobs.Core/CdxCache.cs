namespace StartupJobs.Core;

public interface ICdxCache
{
    Task<string?> GetAsync(string key, CancellationToken cancellationToken = default);
    Task SetAsync(string key, string rawData, CancellationToken cancellationToken = default);
}

public sealed class SqliteCdxCache : ICdxCache
{
    private readonly AppDatabase _db;

    public SqliteCdxCache(AppDatabase db) => _db = db;

    public async Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT RawData FROM CdxCache WHERE UrlPrefix = $key";
        cmd.Parameters.AddWithValue("$key", key);
        return (await cmd.ExecuteScalarAsync(cancellationToken)) as string;
    }

    public async Task SetAsync(string key, string rawData, CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO CdxCache (UrlPrefix, FetchedAt, RawData) VALUES ($key, $fetchedAt, $rawData)
            ON CONFLICT(UrlPrefix) DO UPDATE SET FetchedAt = excluded.FetchedAt, RawData = excluded.RawData
            """;
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$fetchedAt", DateTimeOffset.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValue("$rawData", rawData);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }
}

using System.Net.Http;

namespace StartupJobs.Core;

public sealed class WaybackClient
{
    private const string CacheKey = "startupjobs.cz/nabidka";

    private const string ApiUrl =
        "http://web.archive.org/cdx/search/cdx?url=startupjobs.cz/nabidka/*&output=txt&fl=timestamp,original&collapse=urlkey";

    private readonly ICdxCache _cache;

    public WaybackClient(ICdxCache cache)
    {
        _cache = cache;
    }

    public async Task<IReadOnlyList<WaybackEntry>> GetHistoryAsync(
        bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        string? cached = forceRefresh ? null : await _cache.GetAsync(CacheKey, cancellationToken);
        string raw = cached ?? await FetchAndCacheAsync(cancellationToken);

        var entries = new List<WaybackEntry>();
        foreach (var line in raw.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Trim().Split(' ', 2);
            if (parts.Length != 2)
                continue;

            string url = parts[1].Replace("http://", "https://").Replace(":80", "").Trim();
            entries.Add(new WaybackEntry(parts[0], url));
        }

        return entries
            .GroupBy(e => e.Url)
            .Select(g => g.First())
            .ToList();
    }

    private async Task<string> FetchAndCacheAsync(CancellationToken cancellationToken)
    {
        using var httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        httpClient.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");

        string raw = await httpClient.GetStringAsync(ApiUrl, cancellationToken);
        await _cache.SetAsync(CacheKey, raw, cancellationToken);
        return raw;
    }
}

using System.Globalization;

namespace StartupJobs.Core;

/// One historical capture of a URL. Timestamp is the raw CDX format (yyyyMMddHHmmss, UTC).
public sealed record WaybackEntry(string Timestamp, string Url)
{
    public DateTimeOffset CapturedAt => DateTimeOffset.ParseExact(
        Timestamp, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

    /// The raw, unmodified archived resource (no Wayback toolbar/link rewriting) — what we actually
    /// scrape, since the live site may have since changed or removed this page entirely.
    public string SnapshotUrl => $"https://web.archive.org/web/{Timestamp}id_/{Url}";
}

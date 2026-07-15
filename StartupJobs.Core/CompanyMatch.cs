namespace StartupJobs.Core;

public sealed record CompanyMatch(
    string Slug,
    string SourceUrl,
    string SnapshotUrl,
    DateTimeOffset CapturedAt,
    string? PositionTitle,
    string? MatchSnippet,
    string? CompanyName,
    string? LogoUrl);

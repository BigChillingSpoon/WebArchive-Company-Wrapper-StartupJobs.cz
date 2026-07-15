namespace StartupJobs.Core;

public sealed record CompanyProfile(string? Name, string? Description, string? LogoUrl, IReadOnlyList<string> ImageUrls);

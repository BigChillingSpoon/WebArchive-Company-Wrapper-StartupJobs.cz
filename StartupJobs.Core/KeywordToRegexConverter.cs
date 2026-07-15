using System.Text.RegularExpressions;

namespace StartupJobs.Core;

public static class KeywordToRegexConverter
{
    public static IReadOnlyList<string> ParseKeywords(string csv) =>
        csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// Matches keywords anywhere in rendered page text (broad, authoritative check). Word-boundary
    /// anchored on both sides so e.g. ".NET" doesn't match inside "doubleclick.net" or "startupjobs.net" —
    /// real-world testing against archived pages found this false-positive matching cookie-banner text.
    public static Regex BuildContentRegex(IReadOnlyList<string> keywords)
    {
        if (keywords.Count == 0)
            throw new ArgumentException("At least one keyword required.", nameof(keywords));

        string alternation = string.Join('|', keywords.Select(Regex.Escape));
        string pattern = $@"(?<!\w)(?:{alternation})(?!\w)";
        return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled);
    }

    /// Cheap pre-filter over dash-delimited URL slugs, mirroring StartupJobs' "-net-"/"-c-" convention,
    /// so we skip launching Playwright against URLs that can't possibly match.
    public static Regex BuildSlugPrefilterRegex(IReadOnlyList<string> keywords)
    {
        if (keywords.Count == 0)
            throw new ArgumentException("At least one keyword required.", nameof(keywords));

        var slugFragments = keywords.Select(Slugify).Where(s => s.Length > 0);
        string alternation = string.Join('|', slugFragments.Select(Regex.Escape));
        // matches "-{slug}-" or "-{slug}" at end of URL
        string pattern = $"-(?:{alternation})(?:-|$)";
        return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled);
    }

    private static string Slugify(string keyword) =>
        Regex.Replace(keyword.Trim().ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
}

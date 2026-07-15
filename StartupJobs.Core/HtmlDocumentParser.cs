using System.Text.RegularExpressions;
using AngleSharp;
using AngleSharp.Dom;

namespace StartupJobs.Core;

/// Thin wrapper over AngleSharp for the handful of extractions this app needs from
/// StartupJobs.cz pages. All extraction here is heuristic and coupled to that site's current
/// markup — if they restructure their pages, these selectors will need updating.
public sealed record CompanyCardInfo(string? Slug, string? Name, string? LogoUrl);

internal static class HtmlDocumentParser
{
    public static Task<IDocument> ParseAsync(string html, string baseUrl, CancellationToken cancellationToken = default)
    {
        var context = BrowsingContext.New(Configuration.Default);
        return context.OpenAsync(req => req.Content(html).Address(baseUrl), cancellationToken);
    }

    public static string? ExtractCompanySlug(IDocument document) =>
        ExtractSlugFromHref(document.QuerySelector("a[href*='/startup/']")?.GetAttribute("href"));

    /// On a job posting page, the "/startup/{slug}" link is actually a whole company-card element —
    /// it contains the company's display name (h6) and logo (img) right alongside the slug, so all
    /// three can be read from one query instead of a separate trip to the company's own page. The
    /// site uses at least two card layouts though: some anchors contain only the logo image, others
    /// contain a wider cover-photo image *and* the logo — picking "the first img" grabbed the cover
    /// photo on the latter, leaking its "{Name} - Cover photo" alt text into the company name.
    public static CompanyCardInfo ExtractCompanyCard(IDocument document)
    {
        var anchor = document.QuerySelector("a[href*='/startup/']");
        if (anchor is null)
            return new CompanyCardInfo(null, null, null);

        string? slug = ExtractSlugFromHref(anchor.GetAttribute("href"));

        var images = anchor.QuerySelectorAll("img").ToList();
        var logoImg = images.FirstOrDefault(LooksLikeLogo) ?? images.FirstOrDefault();

        string? name = CleanCardName(anchor.QuerySelector("h6")?.TextContent)
            ?? CleanCardName(logoImg?.GetAttribute("alt"));

        string? logoSrc = logoImg?.GetAttribute("src");
        string? logoUrl = string.IsNullOrWhiteSpace(logoSrc) ? null : (ResolveUrl(document.Url, logoSrc) ?? logoSrc);

        return new CompanyCardInfo(slug, name, logoUrl);
    }

    private static bool LooksLikeLogo(IElement img)
    {
        string alt = img.GetAttribute("alt") ?? string.Empty;
        if (alt.Contains("cover", StringComparison.OrdinalIgnoreCase))
            return false;

        string src = img.GetAttribute("src") ?? string.Empty;
        return alt.Contains("logo", StringComparison.OrdinalIgnoreCase)
            || src.Contains("/LOGO/", StringComparison.OrdinalIgnoreCase);
    }

    /// Defensive cleanup for names sourced from an <img alt="{Name} - Logo"> / "{Name} - Cover photo"
    /// fallback (used when no <h6> is found) — strips that suffix so it never leaks into display text.
    private static string? CleanCardName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        string trimmed = raw.Trim();
        int dashIndex = trimmed.LastIndexOf(" - ", StringComparison.Ordinal);
        if (dashIndex <= 0)
            return trimmed;

        string suffix = trimmed[(dashIndex + 3)..];
        bool isKnownImageSuffix =
            suffix.Contains("logo", StringComparison.OrdinalIgnoreCase) ||
            suffix.Contains("cover", StringComparison.OrdinalIgnoreCase) ||
            suffix.Contains("photo", StringComparison.OrdinalIgnoreCase);

        return isKnownImageSuffix ? trimmed[..dashIndex].Trim() : trimmed;
    }

    private static string? ExtractSlugFromHref(string? href)
    {
        if (href is null)
            return null;

        int index = href.IndexOf("/startup/", StringComparison.OrdinalIgnoreCase);
        string slug = href[(index + "/startup/".Length)..].Split('?', '#')[0].Trim('/');
        return slug.Length > 2 && !slug.Equals("hledat", StringComparison.OrdinalIgnoreCase) ? slug : null;
    }

    public static string? ExtractPositionTitle(IDocument document)
    {
        string? raw = FirstNonEmpty(document.QuerySelector("h1")?.TextContent, document.Title);
        if (raw is null)
            return null;

        // Title tags are typically "Position Name | Company - StartupJobs.cz"; keep the lead segment.
        int separatorIndex = raw.IndexOfAny(['|', '–', '—']);
        return (separatorIndex > 0 ? raw[..separatorIndex] : raw).Trim();
    }

    public static string? ExtractMatchSnippet(IDocument document, Regex contentRegex, int contextChars = 80)
    {
        string text = Regex.Replace(ExtractVisibleText(document), @"\s+", " ").Trim();

        var match = contentRegex.Match(text);
        if (!match.Success)
            return null;

        int start = Math.Max(0, match.Index - contextChars);
        int length = Math.Min(text.Length - start, match.Length + contextChars * 2);
        string snippet = text.Substring(start, length).Trim();
        return (start > 0 ? "…" : "") + snippet + (start + length < text.Length ? "…" : "");
    }

    /// The site's meta/og description is a short, deliberately-truncated SEO snippet ("...") — the
    /// real full bio lives in a `.output-content` rich-text block (confirmed against a live company
    /// page). Meta tags are only a fallback for pages that don't have that block.
    public static string? ExtractDescription(IDocument document)
    {
        var container = document.QuerySelector(".output-content");
        string? formatted = container is not null ? FormatRichText(container) : null;
        if (!string.IsNullOrWhiteSpace(formatted))
            return formatted;

        return FirstNonEmpty(
            document.QuerySelector("meta[property='og:description']")?.GetAttribute("content"),
            document.QuerySelector("meta[name='description']")?.GetAttribute("content"));
    }

    /// Walks block-level elements (paragraphs, headings, list items) and joins them with blank lines,
    /// so multi-paragraph descriptions keep their paragraph breaks instead of collapsing into one run.
    private static string FormatRichText(IElement element)
    {
        var lines = new List<string>();
        AppendBlocks(element, lines);
        return string.Join("\n\n", lines.Where(l => !string.IsNullOrWhiteSpace(l)));
    }

    private static void AppendBlocks(IElement element, List<string> lines)
    {
        foreach (var child in element.Children)
        {
            switch (child.TagName.ToLowerInvariant())
            {
                case "p":
                case "blockquote":
                case "h1": case "h2": case "h3": case "h4": case "h5": case "h6":
                    lines.Add(NormalizeWhitespace(child.TextContent));
                    break;
                case "ul":
                case "ol":
                    foreach (var li in child.QuerySelectorAll("li"))
                        lines.Add("• " + NormalizeWhitespace(li.TextContent));
                    break;
                case "br":
                    break;
                default:
                    // Unknown wrapper (commonly a plain div) — recurse so nested paragraphs still work.
                    AppendBlocks(child, lines);
                    break;
            }
        }

        if (element.Children.Length == 0 && !string.IsNullOrWhiteSpace(element.TextContent))
            lines.Add(NormalizeWhitespace(element.TextContent));
    }

    private static string NormalizeWhitespace(string text) => Regex.Replace(text, @"\s+", " ").Trim();

    /// Logo image is identified by alt text ending in "- Logo" (confirmed against live markup) —
    /// distinct from the wider cover-photo image also present on company cards/pages.
    public static string? ExtractLogoUrl(IDocument document)
    {
        var logo = document.QuerySelectorAll("img")
            .FirstOrDefault(img => (img.GetAttribute("alt") ?? string.Empty)
                .Contains("logo", StringComparison.OrdinalIgnoreCase));
        string? src = logo?.GetAttribute("src");
        if (string.IsNullOrWhiteSpace(src))
            return null;

        return ResolveUrl(document.Url, src) ?? src;
    }

    public static string? ExtractCompanyName(IDocument document) =>
        CleanCardName(FirstNonEmpty(
            document.QuerySelector("meta[property='og:title']")?.GetAttribute("content"),
            document.QuerySelector("h1")?.TextContent,
            document.Title));

    public static IReadOnlyList<string> ExtractImageUrls(IDocument document, int maxCount = 12)
    {
        var urls = new List<string>();

        string? ogImage = document.QuerySelector("meta[property='og:image']")?.GetAttribute("content");
        if (!string.IsNullOrWhiteSpace(ogImage))
            urls.Add(ResolveUrl(document.Url, ogImage) ?? ogImage);

        foreach (var img in document.QuerySelectorAll("img"))
        {
            string? src = img.GetAttribute("src");
            if (string.IsNullOrWhiteSpace(src) || src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                continue;

            urls.Add(ResolveUrl(document.Url, src) ?? src);
        }

        return urls.Distinct(StringComparer.OrdinalIgnoreCase).Take(maxCount).ToList();
    }

    /// document.Body.TextContent includes <script>/<style> contents by DOM semantics — Nuxt embeds a
    /// large JSON hydration payload in a <script> tag, which was polluting match snippets. Strip it.
    private static string ExtractVisibleText(IDocument document)
    {
        if (document.Body is null)
            return string.Empty;

        var clone = (IElement)document.Body.Clone(deep: true);
        foreach (var el in clone.QuerySelectorAll("script, style, noscript"))
            el.Remove();

        return clone.TextContent;
    }

    private static string? ResolveUrl(string baseUrl, string relativeOrAbsolute) =>
        Uri.TryCreate(new Uri(baseUrl), relativeOrAbsolute, out var resolved) ? resolved.ToString() : null;

    private static string? FirstNonEmpty(params string?[] candidates) =>
        candidates.Select(c => c?.Trim()).FirstOrDefault(c => !string.IsNullOrEmpty(c));
}

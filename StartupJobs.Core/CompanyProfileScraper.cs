using Microsoft.Playwright;

namespace StartupJobs.Core;

/// Fetches a company's current live profile page on demand (not archived — companies are ongoing
/// entities on the site, so the live page is the relevant one for description/images).
public sealed class CompanyProfileScraper
{
    public async Task<CompanyProfile> FetchAsync(string slug, CancellationToken cancellationToken = default)
    {
        Environment.SetEnvironmentVariable("PLAYWRIGHT_SKIP_VALIDATE_HOST_REQUIREMENTS", "true");

        string url = $"https://startupjobs.cz/startup/{slug}";

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();

        try
        {
            await page.GotoAsync(url, new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
            // This site hydrates its SPA content slightly after the network goes idle.
            await page.WaitForTimeoutAsync(800);
            string html = await page.ContentAsync();
            var document = await HtmlDocumentParser.ParseAsync(html, url, cancellationToken);

            return new CompanyProfile(
                HtmlDocumentParser.ExtractCompanyName(document),
                HtmlDocumentParser.ExtractDescription(document),
                HtmlDocumentParser.ExtractLogoUrl(document),
                HtmlDocumentParser.ExtractImageUrls(document));
        }
        finally
        {
            await page.CloseAsync();
        }
    }
}

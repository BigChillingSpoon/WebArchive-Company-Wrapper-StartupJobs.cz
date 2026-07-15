using System.Text.RegularExpressions;
using System.Threading.Channels;
using Microsoft.Playwright;

namespace StartupJobs.Core;

public sealed class PlaywrightScanner
{
    private readonly int _maxDegreeOfParallelism;

    public PlaywrightScanner(int maxDegreeOfParallelism = 2)
    {
        _maxDegreeOfParallelism = maxDegreeOfParallelism;
    }

    /// Streams a CompanyMatch as soon as each candidate resolves. Multiple postings can map to the
    /// same company slug — that's intentional, callers group by slug for display.
    public async IAsyncEnumerable<CompanyMatch> ScanAsync(
        IReadOnlyList<WaybackEntry> candidates,
        Regex contentRegex,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var channel = Channel.CreateUnbounded<CompanyMatch>();

        _ = Task.Run(async () =>
        {
            Environment.SetEnvironmentVariable("PLAYWRIGHT_SKIP_VALIDATE_HOST_REQUIREMENTS", "true");

            try
            {
                using var playwright = await Playwright.CreateAsync();
                await using var browser = await playwright.Chromium.LaunchAsync(
                    new BrowserTypeLaunchOptions { Headless = true });

                var parallelOptions = new ParallelOptions
                {
                    MaxDegreeOfParallelism = _maxDegreeOfParallelism,
                    CancellationToken = cancellationToken
                };

                await Parallel.ForEachAsync(candidates, parallelOptions, async (entry, ct) =>
                {
                    var page = await browser.NewPageAsync();
                    try
                    {
                        // Navigate to the live URL, not the Wayback snapshot: this site is a client-side
                        // SPA whose JS calls the *current* backend API at runtime regardless of which
                        // archived shell served it, so the snapshot just reports today's "expired" state
                        // for old postings. The live URL is what actually has a chance at real content;
                        // the Wayback capture is only used to know the URL existed and roughly when.
                        await page.GotoAsync(entry.Url, new PageGotoOptions
                        {
                            WaitUntil = WaitUntilState.NetworkIdle,
                            Timeout = 45000
                        });
                        // This site hydrates its SPA content slightly after the network goes idle;
                        // without this, the company link is sometimes not in the DOM yet.
                        await page.WaitForTimeoutAsync(800);

                        string html = await page.ContentAsync();
                        var document = await HtmlDocumentParser.ParseAsync(html, entry.Url, ct);

                        string? snippet = HtmlDocumentParser.ExtractMatchSnippet(document, contentRegex);
                        if (snippet is null)
                            return;

                        var card = HtmlDocumentParser.ExtractCompanyCard(document);
                        if (card.Slug is null)
                            return;

                        string? positionTitle = HtmlDocumentParser.ExtractPositionTitle(document);

                        await channel.Writer.WriteAsync(
                            new CompanyMatch(
                                card.Slug, entry.Url, entry.SnapshotUrl, entry.CapturedAt,
                                positionTitle, snippet, card.Name, card.LogoUrl),
                            ct);
                    }
                    catch (TimeoutException)
                    {
                        // URL didn't load in time; skip.
                    }
                    catch (Exception) when (ct.IsCancellationRequested)
                    {
                        // Scan was cancelled; skip remaining work quietly.
                    }
                    finally
                    {
                        await page.CloseAsync();
                    }
                });

                channel.Writer.Complete();
            }
            catch (Exception ex)
            {
                // Surface launch/network failures (e.g. Playwright browsers not installed) and
                // cancellation to the consumer's `await foreach` instead of losing them as an
                // unobserved exception on this fire-and-forget task.
                channel.Writer.TryComplete(ex);
            }
        }, cancellationToken);

        await foreach (var match in channel.Reader.ReadAllAsync(cancellationToken))
            yield return match;
    }
}

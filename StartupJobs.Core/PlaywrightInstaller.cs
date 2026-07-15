namespace StartupJobs.Core;

/// A packaged/published app has no guarantee the target machine ran `playwright install` —
/// this drives Playwright's own installer programmatically so the app is self-sufficient on first launch.
public static class PlaywrightInstaller
{
    public static Task<int> EnsureChromiumInstalledAsync() =>
        Task.Run(() => Microsoft.Playwright.Program.Main(new[] { "install", "chromium" }));
}

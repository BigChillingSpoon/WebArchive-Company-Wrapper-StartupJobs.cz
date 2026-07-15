namespace StartupJobs.Core;

public static class AppPaths
{
    public static string AppDataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StartupJobsScanner");

    public static string DatabasePath => Path.Combine(AppDataDirectory, "app.db");

    public static void EnsureAppDataDirectory() => Directory.CreateDirectory(AppDataDirectory);
}

# StartupJobs Wayback Scanner

A desktop app that mines the [Wayback Machine](https://web.archive.org/) for historical job postings on [startupjobs.cz](https://startupjobs.cz), matches them against keywords you choose (e.g. `.NET`, `C#`), and gives you a browsable, likable/dislikable list of the companies that were hiring for them.

<p align="center">
  <img src="docs/screenshots/main-window.png" width="800" alt="Main window screenshot with company detail">
</p>

## Features

- Keyword search compiled into a content regex, run against every archived posting page found via the Wayback CDX API
- Sidebar of matching companies — filter, sort, like/dislike, with logos pulled straight from the scrape
- Native detail view: full description, images, and deduped position history per company
- Everything persists to a local SQLite database
- Already-scraped pages are skipped on re-search, so re-running a search only fetches what's new

## Requirements

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- A Chromium install for [Playwright](https://playwright.dev/dotnet/) — the app installs this itself on first launch, nothing to do manually

## Running it

```bash
dotnet run --project StartupJobs.App
```

## Publishing a portable build

```bash
./publish.sh <rid>   # e.g. linux-x64, win-x64, osx-x64, osx-arm64
```

Produces a self-contained folder under `publish/<rid>/` — zip it and run it anywhere, no .NET install required on the target machine.

## Tech stack

Avalonia UI · Playwright · AngleSharp · SQLite

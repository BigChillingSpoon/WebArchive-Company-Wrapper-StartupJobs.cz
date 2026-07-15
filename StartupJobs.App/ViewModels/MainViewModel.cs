using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StartupJobs.Core;

namespace StartupJobs.App.ViewModels;

public enum CompanySortMode
{
    NameAsc,
    FavoritesFirst,
    RecentlyFound,
}

public sealed record SortOption(string Label, CompanySortMode Mode);

public partial class MainViewModel : ViewModelBase
{
    private readonly AppDatabase _db;
    private readonly CompanyRepository _companyRepository;
    private readonly WaybackClient _waybackClient;
    private readonly PlaywrightScanner _scanner;
    private readonly CompanyProfileScraper _profileScraper;
    private readonly SemaphoreSlim _profilePrefetchThrottle = new(3);
    private CancellationTokenSource? _searchCts;

    public ObservableCollection<CompanyViewModel> Companies { get; } = new();
    public ObservableCollection<CompanyViewModel> DisplayedCompanies { get; } = new();

    public IReadOnlyList<SortOption> SortOptions { get; } = new[]
    {
        new SortOption("Name (A-Z)", CompanySortMode.NameAsc),
        new SortOption("Liked first", CompanySortMode.FavoritesFirst),
        new SortOption("Recently found", CompanySortMode.RecentlyFound),
    };

    [ObservableProperty]
    public partial CompanyViewModel? SelectedCompany { get; set; }

    [ObservableProperty]
    public partial string SearchKeywords { get; set; } = ".NET, C#";

    [ObservableProperty]
    public partial string CompanyFilterText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ShowDisliked { get; set; }

    [ObservableProperty]
    public partial SortOption SelectedSortOption { get; set; }

    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsScanning { get; set; }

    public MainViewModel()
    {
        _db = new AppDatabase();
        _companyRepository = new CompanyRepository(_db);
        _waybackClient = new WaybackClient(new SqliteCdxCache(_db));
        _scanner = new PlaywrightScanner();
        _profileScraper = new CompanyProfileScraper();
        SelectedSortOption = SortOptions[0];
    }

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        var startupCompanies = await _companyRepository.GetStartupCompaniesAsync();
        foreach (var record in startupCompanies)
            AddCompany(new CompanyViewModel(record, _companyRepository));

        StatusMessage = Companies.Count > 0
            ? $"Loaded {Companies.Count} companies from last session."
            : "No saved companies yet. Enter keywords and run a search.";

        int exitCode = await PlaywrightInstaller.EnsureChromiumInstalledAsync();
        if (exitCode != 0)
            StatusMessage = "Warning: could not verify/install the Chromium browser Playwright needs. Search may fail.";

        _ = PrefetchProfilesAsync(Companies.ToList());
    }

    private void AddCompany(CompanyViewModel company)
    {
        Companies.Add(company);
        company.PropertyChanged += OnCompanyPropertyChanged;
        RefreshDisplayedCompanies();
    }

    private void OnCompanyPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CompanyViewModel.DisplayName) or nameof(CompanyViewModel.Rating))
            RefreshDisplayedCompanies();
    }

    partial void OnCompanyFilterTextChanged(string value) => RefreshDisplayedCompanies();

    partial void OnShowDislikedChanged(bool value) => RefreshDisplayedCompanies();

    partial void OnSelectedSortOptionChanged(SortOption value) => RefreshDisplayedCompanies();

    /// Reconciles DisplayedCompanies to the desired filtered/sorted order via targeted Insert/Move/Remove
    /// instead of Clear+rebuild. A full Clear momentarily drops the ListBox's bound SelectedItem to null
    /// and back, which was re-triggering the detail panel's load and resetting scroll position while the
    /// user was mid-read — this keeps the selected item in the collection the whole time.
    private void RefreshDisplayedCompanies()
    {
        var desired = ComputeVisibleOrderedCompanies();

        for (int i = DisplayedCompanies.Count - 1; i >= 0; i--)
            if (!desired.Contains(DisplayedCompanies[i]))
                DisplayedCompanies.RemoveAt(i);

        for (int i = 0; i < desired.Count; i++)
        {
            var company = desired[i];
            int currentIndex = DisplayedCompanies.IndexOf(company);
            if (currentIndex < 0)
                DisplayedCompanies.Insert(i, company);
            else if (currentIndex != i)
                DisplayedCompanies.Move(currentIndex, i);
        }
    }

    private List<CompanyViewModel> ComputeVisibleOrderedCompanies()
    {
        IEnumerable<CompanyViewModel> query = Companies;

        if (!ShowDisliked)
            query = query.Where(c => c.Rating != CompanyRating.Disliked);

        if (!string.IsNullOrWhiteSpace(CompanyFilterText))
        {
            string needle = CompanyFilterText.Trim();
            query = query.Where(c =>
                c.DisplayName.Contains(needle, System.StringComparison.OrdinalIgnoreCase) ||
                c.Slug.Contains(needle, System.StringComparison.OrdinalIgnoreCase));
        }

        query = SelectedSortOption.Mode switch
        {
            CompanySortMode.NameAsc => query.OrderBy(c => c.DisplayName, System.StringComparer.OrdinalIgnoreCase),
            CompanySortMode.FavoritesFirst => query
                .OrderByDescending(c => c.IsLiked)
                .ThenBy(c => c.DisplayName, System.StringComparer.OrdinalIgnoreCase),
            // Companies is already in discovery order, so no re-sort needed here.
            CompanySortMode.RecentlyFound => query,
            _ => query,
        };

        return query.ToList();
    }

    private async Task PrefetchProfilesAsync(IReadOnlyList<CompanyViewModel> companies)
    {
        var tasks = companies.Select(async company =>
        {
            // The selected company already loads its own full profile via OnSelectedCompanyChanged;
            // don't race a second concurrent fetch for the same slug.
            if (company == SelectedCompany)
                return;

            await _profilePrefetchThrottle.WaitAsync();
            try
            {
                await EnsureProfileLoadedAsync(company);
            }
            finally
            {
                _profilePrefetchThrottle.Release();
            }
        });

        await Task.WhenAll(tasks);
    }

    [RelayCommand(CanExecute = nameof(CanSearch))]
    private async Task SearchAsync()
    {
        _searchCts = new CancellationTokenSource();
        var token = _searchCts.Token;
        IsScanning = true;

        try
        {
            var keywords = KeywordToRegexConverter.ParseKeywords(SearchKeywords);
            var contentRegex = KeywordToRegexConverter.BuildContentRegex(keywords);
            var slugRegex = KeywordToRegexConverter.BuildSlugPrefilterRegex(keywords);

            StatusMessage = "Fetching Wayback Machine history...";
            var allEntries = await _waybackClient.GetHistoryAsync(cancellationToken: token);
            var targetEntries = allEntries.Where(e => slugRegex.IsMatch(e.Url)).ToList();

            // Pages already scraped and saved in a previous search don't need to be fetched again —
            // only genuinely new candidate pages go through Playwright.
            var knownSlugs = await _companyRepository.GetKnownPostingSlugsAsync(token);
            var alreadyScraped = targetEntries.Where(e => knownSlugs.ContainsKey(e.Url)).ToList();
            var toScan = targetEntries.Where(e => !knownSlugs.ContainsKey(e.Url)).ToList();

            StatusMessage = alreadyScraped.Count > 0
                ? $"{alreadyScraped.Count} pages already downloaded, scanning {toScan.Count} new candidate pages..."
                : $"Scanning {toScan.Count} candidate pages...";

            int runId = await _companyRepository.CreateSearchRunAsync(
                string.Join(", ", keywords), contentRegex.ToString(), token);

            foreach (var company in Companies)
                company.PropertyChanged -= OnCompanyPropertyChanged;
            Companies.Clear();
            DisplayedCompanies.Clear();

            int postingsFound = 0;

            if (alreadyScraped.Count > 0)
            {
                await _companyRepository.ReassignSearchRunAsync(alreadyScraped.Select(e => e.Url), runId, token);
                foreach (var entry in alreadyScraped)
                {
                    postingsFound++;
                    await EnsureCompanyInSidebarAsync(knownSlugs[entry.Url], token);
                }
                StatusMessage = $"Reused {alreadyScraped.Count} downloaded pages. Scanning {toScan.Count} new... {postingsFound} postings so far.";
            }

            await foreach (var posting in _scanner.ScanAsync(toScan, contentRegex, token))
            {
                postingsFound++;
                await _companyRepository.RecordJobPostingAsync(runId, posting, token);
                await EnsureCompanyInSidebarAsync(posting.Slug, token);

                StatusMessage = $"Scanning... {postingsFound} postings across {Companies.Count} companies so far.";
            }

            StatusMessage = $"Done - {postingsFound} postings across {Companies.Count} companies.";
            _ = PrefetchProfilesAsync(Companies.ToList());
        }
        catch (System.OperationCanceledException)
        {
            StatusMessage = "Search cancelled.";
        }
        catch (System.Exception ex)
        {
            StatusMessage = $"Error: {ex.Message}";
        }
        finally
        {
            IsScanning = false;
            _searchCts.Dispose();
            _searchCts = null;
        }
    }

    /// Awaits any in-flight like/dislike DB writes — call before the app exits so a rating clicked
    /// right before close isn't lost to a fire-and-forget task getting cut off by process exit.
    public Task FlushPendingSavesAsync() => Task.WhenAll(Companies.Select(c => c.PendingSave));

    private async Task EnsureCompanyInSidebarAsync(string slug, CancellationToken token)
    {
        if (Companies.Any(c => c.Slug == slug))
            return;

        var record = await _companyRepository.GetCompanyAsync(slug, token);
        if (record is not null)
            AddCompany(new CompanyViewModel(record, _companyRepository));
    }

    private bool CanSearch() => !IsScanning && !string.IsNullOrWhiteSpace(SearchKeywords);

    [RelayCommand(CanExecute = nameof(CanCancelSearch))]
    private void CancelSearch() => _searchCts?.Cancel();

    private bool CanCancelSearch() => IsScanning;

    partial void OnIsScanningChanged(bool value)
    {
        SearchCommand.NotifyCanExecuteChanged();
        CancelSearchCommand.NotifyCanExecuteChanged();
    }

    partial void OnSearchKeywordsChanged(string value) => SearchCommand.NotifyCanExecuteChanged();

    partial void OnSelectedCompanyChanged(CompanyViewModel? value)
    {
        if (value is not null)
            _ = LoadCompanyDetailAsync(value);
    }

    private async Task LoadCompanyDetailAsync(CompanyViewModel company)
    {
        var postings = await _companyRepository.GetJobPostingsForCompanyAsync(company.Slug);
        company.SetPostings(postings);
        await EnsureProfileLoadedAsync(company);
    }

    private async Task EnsureProfileLoadedAsync(CompanyViewModel company)
    {
        var cachedProfile = await _companyRepository.GetCompanyProfileAsync(company.Slug);
        if (cachedProfile is not null)
        {
            company.SetProfile(cachedProfile);
            return;
        }

        company.IsLoadingProfile = true;
        try
        {
            var profile = await _profileScraper.FetchAsync(company.Slug);
            await _companyRepository.SaveCompanyProfileAsync(company.Slug, profile);
            company.SetProfile(new CompanyProfileRecord(
                profile.Name, profile.Description, profile.LogoUrl, profile.ImageUrls, System.DateTimeOffset.UtcNow));
        }
        catch (System.Exception ex)
        {
            company.ProfileError = $"Could not load company profile: {ex.Message}";
        }
        finally
        {
            company.IsLoadingProfile = false;
        }
    }
}

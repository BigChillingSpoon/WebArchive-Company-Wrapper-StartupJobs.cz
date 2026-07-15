using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StartupJobs.Core;

namespace StartupJobs.App.ViewModels;

public partial class CompanyViewModel : ObservableObject
{
    private readonly CompanyRepository _repository;

    public string Slug { get; }

    [ObservableProperty]
    public partial CompanyRating Rating { get; set; }

    public bool IsLiked => Rating == CompanyRating.Liked;
    public bool IsDisliked => Rating == CompanyRating.Disliked;

    /// The write is fire-and-forget from the UI's perspective (no spinner on a star click), but the
    /// task itself is kept so the app can await it on shutdown — otherwise a like/dislike clicked right
    /// before closing the window can lose the race against process exit and never reach the DB.
    public Task PendingSave { get; private set; } = Task.CompletedTask;

    partial void OnRatingChanged(CompanyRating value)
    {
        OnPropertyChanged(nameof(IsLiked));
        OnPropertyChanged(nameof(IsDisliked));
        PendingSave = _repository.SetRatingAsync(Slug, value);
    }

    [RelayCommand]
    private void ToggleLike() => Rating = Rating == CompanyRating.Liked ? CompanyRating.None : CompanyRating.Liked;

    [RelayCommand]
    private void ToggleDislike() => Rating = Rating == CompanyRating.Disliked ? CompanyRating.None : CompanyRating.Disliked;

    public ObservableCollection<JobPostingViewModel> Postings { get; } = new();
    public ObservableCollection<string> ImageUrls { get; } = new();

    [ObservableProperty]
    public partial string? ProfileName { get; set; }

    public string DisplayName => ProfileName ?? Slug;

    partial void OnProfileNameChanged(string? value) => OnPropertyChanged(nameof(DisplayName));

    [ObservableProperty]
    public partial string? LogoUrl { get; set; }

    [ObservableProperty]
    public partial string? Description { get; set; }

    [ObservableProperty]
    public partial bool IsLoadingProfile { get; set; }

    [ObservableProperty]
    public partial string? ProfileError { get; set; }

    public CompanyViewModel(CompanyRecord record, CompanyRepository repository)
    {
        // _repository must be assigned before Rating: setting Rating fires OnRatingChanged, which
        // writes through _repository — for any company loaded with a non-default (Liked/Disliked)
        // rating, that ran before this field was assigned and threw a NullReferenceException.
        _repository = repository;
        Slug = record.Slug;
        Rating = record.Rating;
        ProfileName = record.ProfileName;
        LogoUrl = record.ProfileLogoUrl;
    }

    public void SetPostings(IEnumerable<JobPostingRecord> postings)
    {
        Postings.Clear();
        foreach (var posting in postings)
            Postings.Add(new JobPostingViewModel(posting));
    }

    public void SetProfile(CompanyProfileRecord profile)
    {
        ProfileName = profile.Name;
        LogoUrl = profile.LogoUrl;
        Description = profile.Description;
        ImageUrls.Clear();
        foreach (var url in profile.ImageUrls)
            ImageUrls.Add(url);
        ProfileError = null;
    }
}

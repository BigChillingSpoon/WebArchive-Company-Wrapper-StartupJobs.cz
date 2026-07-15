using System;
using StartupJobs.Core;

namespace StartupJobs.App.ViewModels;

public sealed class JobPostingViewModel
{
    public string PositionTitle { get; }
    public DateTimeOffset FirstSeenAt { get; }

    public JobPostingViewModel(JobPostingRecord record)
    {
        PositionTitle = record.PositionTitle;
        FirstSeenAt = record.FirstSeenAt;
    }
}

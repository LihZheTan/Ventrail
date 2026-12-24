using System;
using CommunityToolkit.Mvvm.ComponentModel;
using Ventrail.Models;

namespace Ventrail.ViewModels;

/// <summary>
/// The progress card on Home (level, streak, this week, badges) and the guide's cheers after a save.
/// It is there to make saving versions a habit, and can be turned off in Settings.
/// </summary>
public partial class MainDashboardViewModel
{
    /// <summary>Settings: show the progress card and the guide's cheers.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProgressVisible))]
    private bool _showProgress = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressMessage), nameof(ProgressPoseImage))]
    private FolderProgress _progress = FolderProgress.From(Array.Empty<CommitNode>(), DateTime.Now);

    public bool IsProgressVisible => ShowProgress && HasRepo;

    // After every scan, and when Home opens (the day may have changed since).
    private void RefreshProgress()
    {
        Progress = FolderProgress.From(History, DateTime.Now);
        OnPropertyChanged(nameof(IsProgressVisible));
    }

    /// <summary>What the guide says on the card. Only suggests saving when there is something to save.</summary>
    public string ProgressMessage
    {
        get
        {
            if (Progress.Versions == 0)
            {
                return "Save your first version and I'll start keeping count!";
            }
            if (Progress.SavedToday)
            {
                return Changes.Count == 0
                    ? "You've saved today. Great work!"
                    : $"You've saved today! {Count(Changes.Count, "newer change")} can go in your next version.";
            }
            if (Changes.Count == 0)
            {
                return "Nothing new to save right now. I'll be here when you change something.";
            }
            return Progress.StreakDays > 0
                ? $"Save your {Count(Changes.Count, "change")} today to make it {Progress.StreakDays + 1} days in a row!"
                : $"You have {Count(Changes.Count, "unsaved change")}. Save a version to fill in today!";
        }
    }

    public string ProgressPoseImage
    {
        get
        {
            string pose = Progress.Versions == 0 ? "wave"
                        : Progress.SavedToday ? "ready"
                        : Changes.Count > 0 ? "changes"
                        : "history";
            return $"pack://application:,,,/Ventrail;component/Assets/Mascot/{pose}.png";
        }
    }

    // After a save. The one-time "Your first version is saved!" tip goes first.
    private void CelebrateProgress(FolderProgress before)
    {
        if (ShowProgress && FolderProgress.CelebrationFor(before, Progress) is { } cheer)
        {
            CurrentTip = cheer;
        }
    }
}

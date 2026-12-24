using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ventrail.Models;

namespace Ventrail.ViewModels;

/// <summary>
/// The Settings page (how Ventrail behaves, remembered between sessions) and the welcome tour:
/// a short guided walk through the window that first-time users can take or skip, and that can be
/// started again from Settings.
/// </summary>
public partial class MainDashboardViewModel
{
    // ===================== Settings =====================

    private bool _hasSeenTour;
    private bool _loadingSettings;

    /// <summary>Open the most recent repository when Ventrail starts.</summary>
    [ObservableProperty] private bool _reopenLastRepository;

    /// <summary>Ask before deleting on the Files page.</summary>
    [ObservableProperty] private bool _confirmBeforeDelete = true;

    /// <summary>Show descriptions when the mouse rests on a button (read by the window).</summary>
    [ObservableProperty] private bool _showHoverTips = true;

    /// <summary>How long notifications stay, in seconds (Settings offers 3, 4 and 8).</summary>
    [ObservableProperty] private int _notificationSeconds = 4;

    /// <summary>The guide gives a one-time tip the first time something happens.</summary>
    [ObservableProperty] private bool _showGuideTips = true;

    /// <summary>The most recent repository, if Ventrail should open it at startup (else null).</summary>
    public string? RepositoryToReopen =>
        ReopenLastRepository && RecentRepositories.Count > 0 ? RecentRepositories[0] : null;

    private void LoadSettings()
    {
        var s = _settingsStore.Load();
        _loadingSettings = true;
        _hasSeenTour = s.HasSeenTour;
        ReopenLastRepository = s.ReopenLastRepository;
        ConfirmBeforeDelete = s.ConfirmBeforeDelete;
        ShowHoverTips = s.ShowHoverTips;
        NotificationSeconds = s.NotificationSeconds;
        ShowGuideTips = s.ShowGuideTips;
        ShowProgress = s.ShowProgress;
        ShowWorkAlerts = s.ShowWorkAlerts;
        _seenTips.Clear();
        _seenTips.UnionWith(s.SeenTips ?? new List<string>());
        _loadingSettings = false;
    }

    private void SaveSettings()
    {
        if (_loadingSettings)
        {
            return;
        }
        _settingsStore.Save(new AppSettings
        {
            HasSeenTour = _hasSeenTour,
            ReopenLastRepository = ReopenLastRepository,
            ConfirmBeforeDelete = ConfirmBeforeDelete,
            ShowHoverTips = ShowHoverTips,
            NotificationSeconds = NotificationSeconds,
            ShowGuideTips = ShowGuideTips,
            ShowProgress = ShowProgress,
            ShowWorkAlerts = ShowWorkAlerts,
            SeenTips = new List<string>(_seenTips)
        });
    }

    partial void OnReopenLastRepositoryChanged(bool value) => SaveSettings();
    partial void OnConfirmBeforeDeleteChanged(bool value) => SaveSettings();
    partial void OnShowHoverTipsChanged(bool value) => SaveSettings();
    partial void OnNotificationSecondsChanged(int value) => SaveSettings();
    partial void OnShowProgressChanged(bool value) => SaveSettings();
    partial void OnShowGuideTipsChanged(bool value)
    {
        if (!value)
        {
            CurrentTip = null;
        }
        SaveSettings();
    }

    [RelayCommand]
    private void NavigateToSettings()
    {
        CurrentPage = AppPage.Settings;
    }

    /// <summary>Settings page: put every choice back to how it was when Ventrail was installed.</summary>
    [RelayCommand]
    private async System.Threading.Tasks.Task ResetSettingsAsync()
    {
        if (!await AskAsync("Reset settings?",
                "All settings on this page go back to how they were when Ventrail was installed. " +
                "Your repositories and saved versions are not touched.", "Reset", "Cancel", ""))
        {
            return;
        }
        var defaults = new AppSettings();
        _loadingSettings = true;
        ReopenLastRepository = defaults.ReopenLastRepository;
        ConfirmBeforeDelete = defaults.ConfirmBeforeDelete;
        ShowHoverTips = defaults.ShowHoverTips;
        NotificationSeconds = defaults.NotificationSeconds;
        ShowGuideTips = defaults.ShowGuideTips;   // tips already seen stay seen
        ShowProgress = defaults.ShowProgress;
        ShowWorkAlerts = defaults.ShowWorkAlerts;
        _loadingSettings = false;
        SaveSettings();
        ShowToast("Settings are back to their defaults.", ToastKind.Success);
    }

    // ===================== Welcome tour =====================

    public IReadOnlyList<TourStep> TourSteps { get; } = new[]
    {
        new TourStep("", "What Ventrail does",
            "Ventrail keeps a history of a folder for you. Each time you save a version, it remembers exactly " +
            "what your files looked like, so you can always go back. Behind the scenes it uses Git, the tool " +
            "programmers use, but you never have to type a Git command.", "explain"),
        new TourStep("repository", "Your repository",
            "A repository is simply a folder that Ventrail keeps track of. Click here to open a folder, " +
            "start tracking a new one, or switch between folders you've used before.", "repository"),
        new TourStep("changes", "Changes",
            "Every file you edit, add or delete shows up here. Tick the ones you want and save them as a " +
            "new version with a short note about what you did.", "changes"),
        new TourStep("history", "History",
            "Every version you've saved, newest first. Click one to see what changed, line by line, " +
            "or bring back an older copy of a file.", "history"),
        new TourStep("files", "Files",
            "Create folders, rename, move or delete files. Before anything happens, Ventrail tells you " +
            "what it means for your saved versions.", "files"),
        new TourStep("network", "Network",
            "Share versions directly with other computers on your network. Nothing goes through the " +
            "internet or the cloud.", "network"),
        new TourStep("settings", "Settings",
            "Change how Ventrail behaves, and take this tour again whenever you like. That's it, " +
            "you're ready to go!", "ready")
    };

    /// <summary>The first-run card: "Want a quick tour?" with Show me around / Skip.</summary>
    [ObservableProperty] private bool _isTourOfferOpen;

    [ObservableProperty] private bool _isTourOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentTourStep), nameof(TourProgressText), nameof(IsFirstTourStep),
                              nameof(IsLastTourStep), nameof(TourNextText))]
    private int _tourIndex;

    public TourStep CurrentTourStep => TourSteps[System.Math.Clamp(TourIndex, 0, TourSteps.Count - 1)];
    public string TourProgressText => $"{TourIndex + 1} of {TourSteps.Count}";
    public bool IsFirstTourStep => TourIndex == 0;
    public bool IsLastTourStep => TourIndex == TourSteps.Count - 1;
    public string TourNextText => IsLastTourStep ? "Done" : "Next";

    /// <summary>Called once the window is shown: offers the tour to someone who has never seen it.</summary>
    public void OfferTourIfFirstRun()
    {
        if (!_hasSeenTour)
        {
            IsTourOfferOpen = true;
        }
    }

    [RelayCommand]
    private void StartTour()
    {
        IsTourOfferOpen = false;
        IsDialogOpen = false;
        CurrentTip = null;
        TourIndex = 0;
        IsTourOpen = true;
        MarkTourSeen();
    }

    /// <summary>"Skip for now" on the first-run card.</summary>
    [RelayCommand]
    private void SkipTourOffer()
    {
        IsTourOfferOpen = false;
        MarkTourSeen();
        ShowToast("No problem. You can take the tour any time from Settings.");
    }

    [RelayCommand]
    private void NextTourStep()
    {
        if (IsLastTourStep)
        {
            EndTour();
            ShowToast("Tour finished. Have fun with Ventrail!", ToastKind.Success);
        }
        else
        {
            TourIndex++;
        }
    }

    [RelayCommand]
    private void PreviousTourStep()
    {
        if (TourIndex > 0)
        {
            TourIndex--;
        }
    }

    /// <summary>"Skip tour" (or Esc) part-way through, and the end of the last step.</summary>
    [RelayCommand]
    private void EndTour()
    {
        IsTourOpen = false;
        MarkTourSeen();
    }

    private void MarkTourSeen()
    {
        if (!_hasSeenTour)
        {
            _hasSeenTour = true;
            SaveSettings();
        }
    }
}

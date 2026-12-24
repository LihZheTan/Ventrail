using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ventrail.Models;
using Ventrail.Services.Implementations;

namespace Ventrail.ViewModels;

/// <summary>
/// Context-aware help: things that change with what the user is doing.
///  - The "What next?" card on Home (save your changes / get a newer version / all saved ...).
///  - The red count on Changes and the window title ("Thesis (4 unsaved)").
///  - Spotting temporary files (Word lock files, Thumbs.db ...) and offering to ignore them.
///  - One-time tips from the guide character the first time something happens.
///  - "See this file's history": History filtered to the versions that changed one file.
///  - Saving unsaved edits before an older copy of the file replaces them.
/// </summary>
public partial class MainDashboardViewModel
{
    /// <summary>Re-reads everything on this page that depends on the folder's state.</summary>
    private void UpdateContext()
    {
        RefreshProgress();
        RefreshWorkAlerts();   // also Home's "What next?"
        OnPropertyChanged(nameof(UnsavedBadgeTip));
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(JunkFiles));
        OnPropertyChanged(nameof(HasJunkFiles));
        OnPropertyChanged(nameof(JunkSummary));
        OnPropertyChanged(nameof(SelectedFileIsJunk));
        OnPropertyChanged(nameof(SelectedFileTickText));
        ShowFileHistoryCommand.NotifyCanExecuteChanged();
        if (HasJunkFiles && CurrentPage == AppPage.Staging)
        {
            ShowTip("first-junk");
        }
    }

    private static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";

    // ===================== Unsaved count and window title =====================

    /// <summary>Tooltip on the red number next to Changes in the sidebar.</summary>
    public string UnsavedBadgeTip
    {
        get
        {
            if (Changes.Count == 0)
            {
                return "Everything is saved";
            }
            string ticked = StagedCount > 0 ? $" ({StagedCount} ticked)" : string.Empty;
            return $"{Count(Changes.Count, "file")} changed since your last saved version{ticked}. Save a version to keep them.";
        }
    }

    /// <summary>"Thesis (4 unsaved) - Ventrail": also what the taskbar shows.</summary>
    public string WindowTitle =>
        !HasRepo ? "Ventrail"
        : Changes.Count == 0 ? $"{RepoName} - Ventrail"
        : $"{RepoName} ({Changes.Count} unsaved) - Ventrail";

    // ===================== "What next?" on Home =====================

    // A paired computer offers a version of this folder that isn't in our history yet.
    private OfferedRepository? UpdateOffer =>
        !HasRepo ? null
        : ActivePeers.Where(p => p.IsPaired).SelectMany(p => p.Repositories)
                     .FirstOrDefault(o => o.IsCurrentRepository && o.HeadHash.Length > 0 && History.All(h => h.Hash != o.HeadHash));

    // A brand-new folder only has Ventrail's own starter .gitignore: nothing of the user's to save yet.
    private bool HasOnlyStarterFile => History.Count == 0 && Changes.All(c => c.FilePath == ".gitignore");

    /// <summary>The one thing most worth doing now, worked out from the folder's state.</summary>
    public NextStep NextStep
    {
        get
        {
            if (!HasRepo)
            {
                return RecentRepositories.Count > 0
                    ? new NextStep(NextStepKind.ReopenRecent, "Pick up where you left off",
                        $"Last time you were working in {FolderName(RecentRepositories[0])}.", $"Open {FolderName(RecentRepositories[0])}", "")
                    : new NextStep(NextStepKind.OpenFolder, "Choose a folder to start",
                        "Pick the folder you're working in, for example your thesis or a project. Ventrail starts keeping its history.",
                        "Open a folder", "");
            }

            if (Warning is { } warning)
            {
                return new NextStep(NextStepKind.CheckChange, warning.Title, warning.Text, "Check it", "\uE7BA");
            }

            if (Changes.Count > 0 && !HasOnlyStarterFile)
            {
                int modified = Changes.Count(c => c.TrackStatus is "Modified" or "Renamed");
                int added = Changes.Count(c => c.TrackStatus == "Added");
                int deleted = Changes.Count(c => c.TrackStatus == "Deleted");
                var parts = new List<string>();
                if (modified > 0) parts.Add($"changed {Count(modified, "file")}");
                if (added > 0) parts.Add(parts.Count == 0 ? $"added {Count(added, "file")}" : $"added {added}");
                if (deleted > 0) parts.Add(parts.Count == 0 ? $"deleted {Count(deleted, "file")}" : $"deleted {deleted}");
                string what = parts.Count switch
                {
                    1 => parts[0],
                    2 => $"{parts[0]} and {parts[1]}",
                    _ => $"{parts[0]}, {parts[1]} and {parts[2]}"
                };

                if (History.Count == 0)
                {
                    return new NextStep(NextStepKind.FirstSave, "Save your first version",
                        $"You've {what} in {RepoName}. Save a first version so you can always come back to this point.",
                        "Review and save", "");
                }
                // Work that has waited a while gets the reason why it's worth saving now.
                string why = ShowWorkAlerts && UnsavedWork?.Reason(DateTime.Now) is { } reason ? reason + " " : string.Empty;
                return new NextStep(NextStepKind.SaveChanges, $"{Count(Changes.Count, "unsaved change")}",
                    $"You've {what} since your last version ({History[0].RelativeTime}). {why}" +
                    "Save a version so you can always come back to this point.",
                    "Review and save", "");
            }

            if (UpdateOffer is { } offer)
            {
                return new NextStep(NextStepKind.GetUpdates, $"{offer.PeerName} has a newer version",
                    $"{offer.PeerName} has saved versions of {RepoName} that you don't have yet. Get them to work on the latest copy.",
                    "Get latest", "");
            }

            if (History.Count == 0)
            {
                return new NextStep(NextStepKind.AddFiles, "Add your files",
                    $"{RepoName} is empty. Put your files in the folder, then come back to save the first version.",
                    "Show in File Explorer", "");
            }

            return new NextStep(NextStepKind.AllSaved, "Everything is saved",
                $"Your last version, \"{History[0].Message}\", was saved {History[0].RelativeTime}.",
                "See history", "");
        }
    }

    private static string FolderName(string path) => Path.GetFileName(path.TrimEnd('\\', '/'));

    /// <summary>The button on the "What next?" card.</summary>
    [RelayCommand]
    private async Task DoNextStepAsync()
    {
        var step = NextStep;
        switch (step.Kind)
        {
            case NextStepKind.ReopenRecent:
                await InitializeDashboardAsync(RecentRepositories[0]);
                break;
            case NextStepKind.OpenFolder:
                await OpenFolderAsync();
                break;
            case NextStepKind.CheckChange:
                CurrentPage = AppPage.Staging;   // the warning is at the top, with its buttons
                break;
            case NextStepKind.SaveChanges:
            case NextStepKind.FirstSave:
                CurrentPage = AppPage.Staging;
                break;
            case NextStepKind.GetUpdates:
                if (UpdateOffer is { } offer)
                {
                    await DownloadOfferAsync(offer);
                }
                break;
            case NextStepKind.AddFiles:
                ShowInExplorer();
                break;
            case NextStepKind.AllSaved:
                CurrentPage = AppPage.History;
                break;
        }
    }

    // ===================== Temporary ("junk") files =====================

    private readonly HashSet<string> _junkDismissedFor = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>New files that programs make on their own (never saved before, so safe to ignore).</summary>
    public IReadOnlyList<FileAsset> JunkFiles =>
        Changes.Where(f => f.TrackStatus == "Added" && JunkFileDetector.IsJunk(f.FilePath)).ToList();

    /// <summary>Show the "tidy up" note on the Changes page (until "Not now" for this folder).</summary>
    public bool HasJunkFiles => JunkFiles.Count > 0 && !_junkDismissedFor.Contains(CurrentDirectory);

    public string JunkSummary
    {
        get
        {
            var junk = JunkFiles;
            if (junk.Count == 0)
            {
                return string.Empty;
            }
            var kinds = junk.Select(f => JunkFileDetector.Describe(JunkFileDetector.PatternFor(f.FilePath)!)).Distinct().ToList();
            string names = string.Join(", ", junk.Take(2).Select(f => f.FileName)) + (junk.Count > 2 ? $" and {junk.Count - 2} more" : string.Empty);
            if (junk.Count == 1)
            {
                return $"{names} is a temporary file ({kinds[0]}). You don't need to save it.";
            }
            string what = kinds.Count == 1 ? kinds[0] : "files programs make on their own";
            return $"{junk.Count} temporary files ({names}): {what}. You don't need to save them.";
        }
    }

    public bool SelectedFileIsJunk => SelectedFile is { TrackStatus: "Added" } f && JunkFileDetector.IsJunk(f.FilePath);

    /// <summary>
    /// "Ignore them": lists the files' patterns in the folder's .gitignore so they stop showing up,
    /// now and in future. The files themselves are not touched.
    /// </summary>
    [RelayCommand]
    private Task IgnoreJunkAsync(FileAsset? only = null)
    {
        return RunBusyAsync("Tidying up the list...", async () =>
        {
            var junk = only is null ? JunkFiles.ToList()
                     : JunkFiles.Where(f => JunkFileDetector.PatternFor(f.FilePath) == JunkFileDetector.PatternFor(only.FilePath)).ToList();
            if (junk.Count == 0)
            {
                return;
            }

            var patterns = junk.Select(f => JunkFileDetector.PatternFor(f.FilePath)!).Distinct().ToList();
            foreach (var f in junk.Where(f => f.IsStaged))
            {
                string path = f.FilePath;
                await Background(() => _repo.Unstage(path));   // ticked new files would otherwise still be saved
            }
            await Background(() => _repo.IgnorePatterns(patterns));
            await ReloadAsync();

            LogActivity($"Ignored {Count(junk.Count, "temporary file")} ({string.Join(", ", patterns)})");
            ShowToast($"Done: {Count(junk.Count, "temporary file")} won't show up again. They're listed in a small file " +
                      "called .gitignore, which you can save with your next version.", ToastKind.Success, 6);
        });
    }

    /// <summary>Right-click "Ignore files like this" on one temporary file.</summary>
    [RelayCommand]
    private Task IgnoreSelectedJunkAsync() => SelectedFile is { } f ? IgnoreJunkAsync(f) : Task.CompletedTask;

    [RelayCommand]
    private void DismissJunk()
    {
        _junkDismissedFor.Add(CurrentDirectory);
        OnPropertyChanged(nameof(HasJunkFiles));
    }

    // ===================== Tips from the guide =====================

    private readonly HashSet<string> _seenTips = new();

    private static readonly Dictionary<string, GuideTip> Tips = new[]
    {
        new GuideTip("first-save", "Your first version is saved!",
            "You can find it in History any time, and bring back an older copy of any file from there.",
            "ready", TipAction.OpenHistory, "Open History"),
        new GuideTip("first-history", "This is your timeline",
            "Click a version to see what it changed, line by line. Pick a file and press Restore to bring that copy back.",
            "history"),
        new GuideTip("first-restore", "The old copy is back",
            "It shows up in Changes like any other edit. Save a version to keep it, or undo it from there.",
            "repository", TipAction.OpenChanges, "Open Changes"),
        new GuideTip("first-files", "Tidy up safely here",
            "Rename, move or delete files here and Ventrail keeps your history in step. Deleted files go to the Recycle Bin.",
            "files"),
        new GuideTip("first-network", "Sharing with your team",
            "Both computers need Ventrail open with sharing on. Pair once with a 6-digit code, then send versions straight across.",
            "network"),
        new GuideTip("first-junk", "Spring cleaning",
            "Programs like Word leave temporary files behind. Click \"Ignore them\" and Ventrail won't list them again.",
            "changes"),
    }.ToDictionary(t => t.Id);

    /// <summary>The tip on screen (null = none).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTipVisible))]
    private GuideTip? _currentTip;

    // Hidden while a question is on screen (it would sit on top of the dimmed window), back afterwards.
    public bool IsTipVisible => CurrentTip is not null && !IsDialogOpen;

    partial void OnIsDialogOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(IsTipVisible));
        RunPendingCheck();   // a live check waits while a question is open
    }

    /// <summary>Every tip Ventrail can give (for the tests and the user guide).</summary>
    public static IReadOnlyCollection<GuideTip> AllTips => Tips.Values;

    /// <summary>
    /// Shows a tip if it hasn't been shown before (each tip appears once, ever), tips are on,
    /// and the tour isn't running. Returns true if it was shown.
    /// </summary>
    public bool ShowTip(string id)
    {
        if (!ShowGuideTips || IsTourOpen || IsTourOfferOpen || _seenTips.Contains(id) || !Tips.TryGetValue(id, out var tip))
        {
            return false;
        }
        _seenTips.Add(id);
        SaveSettings();
        CurrentTip = tip;
        return true;
    }

    [RelayCommand]
    private void DismissTip() => CurrentTip = null;

    [RelayCommand]
    private void DoTipAction()
    {
        var action = CurrentTip?.Action;
        CurrentTip = null;   // first, so the page it opens can show its own tip
        switch (action)
        {
            case TipAction.OpenHistory when HasRepo:
                CurrentPage = AppPage.History;
                break;
            case TipAction.OpenChanges when HasRepo:
                CurrentPage = AppPage.Staging;
                break;
            case TipAction.OpenHome:
                CurrentPage = AppPage.Welcome;
                break;
        }
    }

    /// <summary>Settings: "Show the tips again".</summary>
    [RelayCommand]
    private void ResetTips()
    {
        _seenTips.Clear();
        ShowGuideTips = true;
        SaveSettings();
        ShowToast("The guide's tips will show again, each the first time it fits.", ToastKind.Success);
    }

    // A page opened: some tips belong to the first visit.
    private void OnPageShownForTips(AppPage page)
    {
        CurrentTip = null;   // a tip is about the page it appeared on
        switch (page)
        {
            case AppPage.Welcome:
                RefreshProgress();
                break;
            case AppPage.History when HasHistory:
                ShowTip("first-history");
                break;
            case AppPage.Files when HasRepo:
                ShowTip("first-files");
                break;
            case AppPage.Network:
                ShowTip("first-network");
                break;
            case AppPage.Staging when HasJunkFiles:
                ShowTip("first-junk");
                break;
        }
    }

    // ===================== One file's history =====================

    /// <summary>What the History timeline shows: every version, or only those that changed one file.</summary>
    public ObservableCollection<CommitNode> HistoryView { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHistoryFilter), nameof(HistoryFilterName))]
    private string _historyFilterPath = string.Empty;

    public bool HasHistoryFilter => HistoryFilterPath.Length > 0;
    public string HistoryFilterName => Path.GetFileName(HistoryFilterPath);

    private HashSet<string> _historyFilterHashes = new();

    private void RebuildHistoryView()
    {
        HistoryView.Clear();
        foreach (var c in History.Where(c => !HasHistoryFilter || _historyFilterHashes.Contains(c.Hash)))
        {
            HistoryView.Add(c);
        }
    }

    // Versions that changed the file (or anything in the folder), newest first; the last 500 at most.
    private async Task<HashSet<string>> VersionsTouchingAsync(string path)
    {
        var hashes = History.Take(500).Select(c => c.Hash).ToList();
        return await Background(() => hashes.Where(h => _repo.GetFilesInCommit(h)
            .Any(f => f.FilePath == path || f.FilePath.StartsWith(path + "/", StringComparison.Ordinal))).ToHashSet());
    }

    private bool CanShowFileHistory(string? path) => HasRepo && HasHistory && !string.IsNullOrWhiteSpace(path);

    /// <summary>Right-click "See this file's history": History, showing only the versions that changed it.</summary>
    [RelayCommand(CanExecute = nameof(CanShowFileHistory))]
    private Task ShowFileHistoryAsync(string? path)
    {
        string clean = (path ?? string.Empty).Replace('\\', '/').Trim('/');
        return RunBusyAsync("Finding the versions that changed this file...", async () =>
        {
            var matches = await VersionsTouchingAsync(clean);
            if (matches.Count == 0)
            {
                ShowToast($"No saved version has changed {Path.GetFileName(clean)} yet.");
                return;
            }

            _historyFilterHashes = matches;
            HistoryFilterPath = clean;
            RebuildHistoryView();
            CurrentPage = AppPage.History;
            SelectedCommit = HistoryView.FirstOrDefault();
            SelectedCommitFile = CommitFiles.FirstOrDefault(f => f.FilePath == clean) ?? SelectedCommitFile;
            StatusText = $"{Count(matches.Count, "version")} changed {Path.GetFileName(clean)}.";
        });
    }

    /// <summary>"Show all versions" above a filtered timeline.</summary>
    [RelayCommand]
    private void ClearHistoryFilter()
    {
        string? keep = SelectedCommit?.Hash;
        HistoryFilterPath = string.Empty;
        _historyFilterHashes.Clear();
        RebuildHistoryView();
        SelectedCommit = History.FirstOrDefault(c => c.Hash == keep);
    }

    // After a scan, a filtered timeline is worked out again (a new version may have changed the file).
    private async Task RefreshHistoryFilterAsync()
    {
        if (!HasHistoryFilter)
        {
            return;
        }
        string path = HistoryFilterPath;
        var matches = await VersionsTouchingAsync(path);
        if (path == HistoryFilterPath)
        {
            string? keep = SelectedCommit?.Hash;
            _historyFilterHashes = matches;
            RebuildHistoryView();
            SelectedCommit = History.FirstOrDefault(c => c.Hash == keep);
        }
    }

    // ===================== Right-click menus =====================

    /// <summary>"Tick for the next version" / "Untick" in the Changes list's menu.</summary>
    public string SelectedFileTickText => SelectedFile?.IsStaged == true ? "Untick (leave out of the next version)" : "Tick for the next version";

    [RelayCommand]
    private Task ToggleSelectedStage()
    {
        if (SelectedFile is not { } file)
        {
            return Task.CompletedTask;
        }
        file.IsStaged = !file.IsStaged;
        return ToggleStageAsync(file);
    }

    // History: the selected file as it is in the folder now.
    private string? CommitFileFullPath()
    {
        if (SelectedCommitFile is null || string.IsNullOrEmpty(CurrentDirectory))
        {
            return null;
        }
        string root = Path.GetFullPath(CurrentDirectory);
        string full = Path.GetFullPath(Path.Combine(root, SelectedCommitFile.FilePath.Replace('/', Path.DirectorySeparatorChar)));
        string rootWithSlash = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return full.StartsWith(rootWithSlash, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    [RelayCommand]
    private void OpenCommitFile()
    {
        string? path = CommitFileFullPath();
        if (path is null || !File.Exists(path))
        {
            ShowToast("That file isn't in the folder any more. Use \"Restore this copy\" to bring it back.");
            return;
        }
        OpenInUsualApp(path);
    }

    [RelayCommand]
    private void ShowCommitFileInExplorer()
    {
        string? path = CommitFileFullPath();
        if (path is null)
        {
            return;
        }
        if (File.Exists(path))
        {
            StartShell("explorer.exe", $"/select,\"{path}\"", "File Explorer");
            return;
        }
        string? folder = Path.GetDirectoryName(path);
        while (folder is not null && !Directory.Exists(folder))
        {
            folder = Path.GetDirectoryName(folder);
        }
        StartShell("explorer.exe", $"\"{folder ?? CurrentDirectory}\"", "File Explorer");
    }

    // ===================== Restore: keep unsaved edits first =====================

    /// <summary>
    /// Before an older copy replaces a file with unsaved edits, offers to save those edits as a
    /// version of their own (only that file goes in; other ticks are kept as they were).
    /// Returns false if the user cancelled.
    /// </summary>
    private async Task<bool> OfferToSaveBeforeRestoreAsync(string path, string shortHash)
    {
        var pending = Changes.FirstOrDefault(c => c.FilePath == path && c.TrackStatus != "Deleted");
        if (pending is null)
        {
            return true;   // nothing unsaved in this file: nothing to lose
        }

        string name = Path.GetFileName(path);
        var answer = await AskWithAlternativeAsync(
            "Keep your current edits?",
            $"\"{path}\" has changes you haven't saved yet. Restoring the copy from version {shortHash} replaces them.\n\n" +
            "Save them as a version first, and you can always come back to them.",
            "Save first, then restore", "Restore without saving", "Cancel", "");
        if (answer == DialogAnswer.Cancel)
        {
            return false;
        }
        if (answer == DialogAnswer.Alternative)
        {
            return true;
        }

        // Save just this file: untick the others for a moment, then put their ticks back.
        var otherTicked = Changes.Where(c => c.IsStaged && c.FilePath != path).Select(c => c.FilePath).ToList();
        string message = $"Before restoring {name} from version {shortHash}";
        try
        {
            await Background(() =>
            {
                foreach (string other in otherTicked)
                {
                    _repo.Unstage(other);
                }
                _repo.Stage(path);
                _repo.Commit(message, AuthorName);
            });
        }
        finally
        {
            await Background(() =>
            {
                foreach (string other in otherTicked)
                {
                    _repo.Stage(other);
                }
            });
        }
        await ReloadAsync();
        SessionCommits++;
        SessionFilesSaved++;
        LogActivity($"Version {LatestVersionHash} saved with your edits to {path}, before restoring it");
        return true;
    }
}

using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Ventrail.Models;
using Ventrail.Services.Contracts;
using Ventrail.Services.Implementations;

namespace Ventrail.ViewModels;

/// <summary>
/// The main ViewModel. It turns UI actions into service calls
/// and exposes the data the window binds to. It never touches UI controls directly (MVVM).
///
/// Every dependency is an interface handed in through the constructor, so App.xaml.cs decides
/// whether the real services or the demo/mock ones are used. The ViewModel can't tell the difference.
///
/// Git work runs on a background thread so the window never freezes.
/// </summary>
public partial class MainDashboardViewModel : ObservableObject
{
    private readonly IRepositoryManager _repo;             // Git: changes, versions, restore
    private readonly IIntelligentStorageEngine _ai;        // ML.NET storage advisor
    private readonly INetworkNodeCoordinator _network;     // peer-to-peer sharing
    private readonly ISpecializedFileHandler _fileHandler; // special file formats (not built yet)
    private readonly IRecentRepositoryStore _recent;       // recently opened folders
    private readonly IAppSettingsStore _settingsStore;     // Settings page choices

    public MainDashboardViewModel(
        IRepositoryManager repositoryManager,
        IIntelligentStorageEngine storageEngine,
        INetworkNodeCoordinator networkCoordinator,
        ISpecializedFileHandler fileHandler,
        IRecentRepositoryStore recentStore,
        bool isDemoMode = false,
        IAppSettingsStore? settingsStore = null)
    {
        _repo = repositoryManager;
        _ai = storageEngine;
        _network = networkCoordinator;
        _fileHandler = fileHandler;
        _recent = recentStore;
        _settingsStore = settingsStore ?? new Services.Mock.InMemoryAppSettingsStore();
        IsDemoMode = isDemoMode;
        LoadSettings();
        AuthorName = Environment.UserName;
        LoadRecentRepositories();
        HookNetworkEvents();
    }

    // ---------- state bound by the UI ----------

    public bool IsDemoMode { get; }

    // "Version 1.0.0" on the Welcome page and in About (from <Version> in Ventrail.csproj).
    public string AppVersion
    {
        get
        {
            string text = $"Version {VersionNumber}";
            return IsDemoMode ? text + " · demo data" : text;
        }
    }

    // "1.0.0" from <Version>1.0.0</Version> ("1.1.0 beta" from 1.1.0-beta). The build adds "+<commit id>" after the
    // version, which isn't for people, so it is cut off.
    public static string VersionNumber
    {
        get
        {
            var assembly = typeof(MainDashboardViewModel).Assembly;
            string? info = System.Reflection.CustomAttributeExtensions
                .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(assembly)?.InformationalVersion;
            if (string.IsNullOrEmpty(info))
            {
                var v = assembly.GetName().Version;
                return v is null ? "1.0" : $"{v.Major}.{v.Minor}.{v.Build}";
            }
            int plus = info.IndexOf('+');
            return (plus >= 0 ? info[..plus] : info).Replace('-', ' ');
        }
    }

    // Every changed file, each with an IsStaged (ticked) flag.
    public ObservableCollection<FileAsset> Changes { get; } = new();
    public ObservableCollection<CommitNode> History { get; } = new();
    public ObservableCollection<FileAsset> CommitFiles { get; } = new();   // files in the selected version

    // Computers found on the local network.
    public ObservableCollection<PeerNode> ActivePeers { get; } = new();

    // Recently opened folders, newest first (Welcome page).
    public ObservableCollection<string> RecentRepositories { get; } = new();
    public bool HasRecentRepositories => RecentRepositories.Count > 0;

    // Folder tree for the left pane of the Staging page.
    public ObservableCollection<FolderNode> WorkspaceTree { get; } = new();

    // Which page the sidebar is showing.
    [ObservableProperty] private AppPage _currentPage = AppPage.Welcome;

    // The open folder (empty when none is open).
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRepo), nameof(RepoName), nameof(CanManageFiles))]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand), nameof(StageAllCommand),
                                nameof(CommitCommand), nameof(ShareRepositoryCommand), nameof(AcceptSuggestionCommand),
                                nameof(ShowInExplorerCommand), nameof(NewFolderCommand), nameof(RenameNodeCommand),
                                nameof(MoveNodeCommand), nameof(DeleteNodeCommand), nameof(OpenNodeCommand),
                                nameof(ShowNodeInExplorerCommand))]
    private string _currentDirectory = string.Empty;

    [ObservableProperty] private string _branchName = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand))]
    private string _commitMessage = string.Empty;

    [ObservableProperty] private string _authorName = string.Empty;
    [ObservableProperty] private string _statusText = "Select a folder to start tracking.";
    [ObservableProperty] private string _recommendationText = "Select a changed file to see suggestions.";

    // Storage and sharing tip under the verdict for the selected file.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRecommendationTip))]
    private string _recommendationTip = string.Empty;
    public bool HasRecommendationTip => !string.IsNullOrEmpty(RecommendationTip);

    // The AI suggestion card above the commit box (null when nothing is ticked).
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSuggestionVisible))]
    private CommitSuggestion? _suggestion;

    // "Accept" or "Edit Manually" hides the card until the ticked files change.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSuggestionVisible))]
    private bool _isSuggestionDismissed;

    // Held back while a warning is open: it needs an answer first, and both would hide the file list.
    public bool IsSuggestionVisible => Suggestion is not null && !IsSuggestionDismissed && !HasWarning;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand), nameof(StageAllCommand),
                                nameof(CommitCommand), nameof(ShareRepositoryCommand), nameof(AcceptSuggestionCommand),
                                nameof(ShowInExplorerCommand), nameof(NewFolderCommand), nameof(RenameNodeCommand),
                                nameof(MoveNodeCommand), nameof(DeleteNodeCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedFile))]
    [NotifyCanExecuteChangedFor(nameof(DiscardSelectedFileCommand), nameof(ViewChangesCommand),
                                nameof(OpenSelectedFileCommand), nameof(OpenSelectedFileLocationCommand))]
    private FileAsset? _selectedFile;

    // Full-size comparison overlay.
    [ObservableProperty] private bool _isDiffOpen;
    [ObservableProperty] private FileDiff? _currentDiff;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedCommit))]
    private CommitNode? _selectedCommit;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreSelectedFileCommand))]
    [NotifyPropertyChangedFor(nameof(HasSelectedCommitFile))]
    private FileAsset? _selectedCommitFile;

    public int StagedCount => Changes.Count(c => c.IsStaged);
    public bool HasRepo => !string.IsNullOrEmpty(CurrentDirectory);
    public bool HasSelectedFile => SelectedFile is not null;
    public bool HasChanges => Changes.Count > 0;
    public bool HasHistory => History.Count > 0;
    public bool HasPeers => ActivePeers.Count > 0;
    public string LatestVersionHash => History.FirstOrDefault()?.ShortHash ?? "none yet";
    public bool HasSelectedCommit => SelectedCommit is not null;
    public bool HasSelectedCommitFile => SelectedCommitFile is not null;

    // Folder name only, e.g. "Thesis" (used in headers and the Network page).
    public string RepoName => string.IsNullOrEmpty(CurrentDirectory) ? string.Empty
        : Path.GetFileName(CurrentDirectory.TrimEnd('\\', '/'));

    // ---------- reactions to selection changes (generated "On...Changed" hooks) ----------

    partial void OnSelectedFileChanged(FileAsset? value)
    {
        OnPropertyChanged(nameof(SelectedFileIsJunk));
        OnPropertyChanged(nameof(SelectedFileTickText));
        if (value != null)
            CheckFileRecommendation(value.FilePath);
        _ = LoadInlineDiffAsync(value);   // the comparison shows next to the list
    }

    partial void OnSelectedCommitChanged(CommitNode? value)
    {
        CommitFiles.Clear();
        SelectedCommitFile = null;
        if (value is null)
            return;
        try
        {
            foreach (var f in _repo.GetFilesInCommit(value.Hash))
                CommitFiles.Add(f);
            // Show the first file's line-by-line changes straight away.
            SelectedCommitFile = CommitFiles.FirstOrDefault();
        }
        catch (Exception ex)
        {
            StatusText = $"Could not read that version: {ex.Message}";
        }
    }

    // ---------- opening a folder and checking files ----------

    /// <summary>Opens (or starts tracking) a folder and loads its changes and history.</summary>
    public async Task InitializeDashboardAsync(string folderPath)
    {
        IsLoadingRepository = true;   // spinner overlay
        try
        {
            await RunBusyAsync("Opening folder...", async () =>
            {
                bool ok = await Background(() => _repo.InitRepository(folderPath));
                if (!ok)
                {
                    StatusText = "That folder could not be opened.";
                    ShowToast($"Could not open \"{folderPath}\". Check that the folder still exists.", ToastKind.Error);
                    return;
                }

                CurrentDirectory = _repo.RepoPath;
                await ReloadAsync();
                await RefreshTreeAsync();
                CurrentPage = AppPage.Staging;

                _recent.Add(CurrentDirectory);
                LoadRecentRepositories();

                bool isNew = History.Count == 0;
                LogActivity(isNew ? $"Started tracking {CurrentDirectory}" : $"Opened {CurrentDirectory}");
                StatusText = isNew
                    ? "New tracking started. Stage your files and save your first version."
                    : $"Loaded {History.Count} saved versions.";
                ShowToast(isNew ? $"Ventrail is now tracking {RepoName}" : $"Opened {RepoName}", ToastKind.Success, 3);
            });
        }
        finally
        {
            IsLoadingRepository = false;
        }
    }

    /// <summary>
    /// Shows the advisor's heavy/light verdict for a file (worked out in the background after each
    /// scan), plus a tip on when to save it and how it is sent in blocks when shared.
    /// </summary>
    public void CheckFileRecommendation(string filePath)
    {
        var file = Changes.FirstOrDefault(f => f.FilePath == filePath);
        if (file is null)
        {
            return;
        }

        try
        {
            RecommendationTip = _ai.GetStorageTip(file);
        }
        catch (Exception)   // the advisor must never break the inspector
        {
            RecommendationTip = string.Empty;
        }

        if (file.TrackStatus == "Deleted")
        {
            RecommendationText = "This file was deleted. Saving this change adds nothing to the history.";
        }
        else if (file.Classification is { } verdict)
        {
            RecommendationText = verdict.Summary;
        }
        else if (_advisorAvailable == false)
        {
            RecommendationText = "The storage advisor isn't available (its model file could not be loaded), " +
                                 "so Ventrail only flags files over 50 MB.";
        }
        else
        {
            RecommendationText = "Checking this file...";
        }
    }

    // ---------- commands (buttons) ----------

    [RelayCommand]
    private async Task OpenFolderAsync()
    {
        var dialog = new OpenFolderDialog { Title = "Choose a folder for Ventrail to track" };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        await InitializeDashboardAsync(dialog.FolderName);
    }

    // Clicking a folder in "Recent Repositories" on the Welcome page.
    [RelayCommand]
    private Task OpenRecentAsync(string? folderPath)
    {
        return string.IsNullOrEmpty(folderPath) ? Task.CompletedTask : InitializeDashboardAsync(folderPath);
    }

    private bool CanUseRepo()
    {
        return HasRepo && !IsBusy;
    }

    [RelayCommand(CanExecute = nameof(CanUseRepo))]
    private Task RefreshAsync()
    {
        return RunBusyAsync("Scanning for changes...", async () =>
    {
        await ReloadAsync();
        await RefreshTreeAsync();
    });
    }

    // Page navigation from buttons inside pages (the rail uses radio buttons bound to CurrentPage).
    [RelayCommand]
    private void NavigateToStaging()
    {
        CurrentPage = AppPage.Staging;
    }

    [RelayCommand]
    private void NavigateToHistory()
    {
        CurrentPage = AppPage.History;
    }

    // Also reachable with no folder open, to download a copy from a peer.
    [RelayCommand]
    private void NavigateToNetwork()
    {
        CurrentPage = AppPage.Network;
    }

    [RelayCommand(CanExecute = nameof(CanUseRepo))]
    private Task StageAllAsync()
    {
        return RunBusyAsync("Staging all changes...", async () =>
    {
        await Background(_repo.StageAll);
        await ReloadAsync();
        LogActivity($"{StagedCount} file(s) staged");
    });
    }

    // Ticks or unticks one file. Bound to each file's checkbox.
    [RelayCommand]
    private Task ToggleStageAsync(FileAsset? file)
    {
        return file is null ? Task.CompletedTask :
        RunBusyAsync(file.IsStaged ? "Staging..." : "Unstaging...", async () =>
        {
            // The checkbox has already flipped IsStaged through two-way binding.
            if (file.IsStaged)
            {
                await Background(() => _repo.Stage(file.FilePath));
            }
            else
            {
                await Background(() => _repo.Unstage(file.FilePath));
            }

            await ReloadAsync();
        });
    }

    private bool CanCommit()
    {
        return CanUseRepo() && !string.IsNullOrWhiteSpace(CommitMessage);
    }

    // Saves the ticked files as a new version, with a progress screen.
    [RelayCommand(CanExecute = nameof(CanCommit))]
    private Task CommitAsync()
    {
        return RunBusyAsync("Saving version...", async () =>
    {
        var staged = Changes.Where(c => c.IsStaged).ToList();
        if (staged.Count == 0)
        {
            ShowToast("Tick at least one file before saving a version.");
            return;
        }

        // Every version keeps a full copy of each file, so warn before large files go in.
        var large = staged.Where(f => f.IsLarge).ToList();
        if (large.Count > 0)
        {
            string names = string.Join("\n", large.Take(4).Select(f => $"  • {f.FileName} ({f.DisplaySize})"));
            if (large.Count > 4)
            {
                names += $"\n  • ...and {large.Count - 4} more";
            }

            string total = new FileAsset { SizeInBytes = large.Sum(f => f.SizeInBytes) }.DisplaySize;
            bool saveAnyway = await AskAsync(
                "Save large files?",
                $"{large.Count} of the ticked files {(large.Count == 1 ? "is" : "are")} large:\n{names}\n\n" +
                $"Each saved version keeps a full copy, so this folder's history will grow by about {total}. " +
                "You can untick them and save the rest instead.",
                "Save anyway", "Go back", "");
            if (!saveAnyway)
            {
                LogActivity($"Save cancelled: {large.Count} large file(s) ticked");
                return;
            }
        }

        // A one-line summary plus an optional description, joined the way Git expects.
        string message = string.IsNullOrWhiteSpace(CommitDescription)
            ? CommitMessage.Trim()
            : $"{CommitMessage.Trim()}\n\n{CommitDescription.Trim()}";
        string author = AuthorName, root = CurrentDirectory;
        CommitProgress = 0;
        IsCommitting = true;
        try
        {
            // Check every ticked file (and show its verdict) before the version is written.
            for (int i = 0; i < staged.Count; i++)
            {
                var file = staged[i];
                string verdict = file.Classification is { } c ? $": {c.Label.ToLowerInvariant()} file" : string.Empty;
                CommitProgressText = $"Checking {file.FileName} ({i + 1} of {staged.Count}){verdict}...";
                CommitProgress = 80.0 * i / staged.Count;
                await Background(() =>
                {
                    string full = Path.Combine(root, file.FilePath);
                    if (File.Exists(full))
                    {
                        _ = new FileInfo(full).Length;
                    }
                });
                if (staged.Count <= 20)
                {
                    await Task.Delay(60);   // small commits: let each step be seen
                }
            }

            CommitProgress = 85;
            CommitProgressText = "Writing the new version to history...";
            bool ok = await Background(() => _repo.Commit(message, author));
            if (!ok)
            {
                ShowToast("Nothing was saved: there were no staged changes.");
                return;
            }

            CommitProgress = 100;
            CommitProgressText = "Done";
            CommitMessage = string.Empty;
            CommitDescription = string.Empty;
            var progressBefore = FolderProgress.From(History, DateTime.Now);
            await ReloadAsync();

            string hash = History.FirstOrDefault()?.ShortHash ?? string.Empty;
            SessionCommits++;
            SessionFilesSaved += staged.Count;
            LogActivity($"Version {hash} saved with {staged.Count} file(s): \"{message}\"");
            StatusText = $"Version saved ({hash}).";
            await Task.Delay(350);
            ShowToast($"Version {hash} saved successfully", ToastKind.Success);
            if (!ShowTip("first-save"))
            {
                CelebrateProgress(progressBefore);
            }
        }
        finally
        {
            IsCommitting = false;
        }
    });
    }

    // Sharing and the firewall steps are in MainDashboardViewModel.Network.cs.

    private bool CanRestore()
    {
        return SelectedCommit is not null && SelectedCommitFile is not null;
    }

    [RelayCommand(CanExecute = nameof(CanRestore))]
    private Task RestoreSelectedFileAsync()
    {
        return RunBusyAsync("Restoring file...", async () =>
    {
        string path = SelectedCommitFile!.FilePath, hash = SelectedCommit!.Hash;

        // Unsaved edits in this file? Offer to save them first (that answer also confirms the restore).
        bool hasEdits = Changes.Any(c => c.FilePath == path && c.TrackStatus != "Deleted");
        if (hasEdits)
        {
            if (!await OfferToSaveBeforeRestoreAsync(path, hash[..7]))
            {
                return;
            }
        }
        else if (!await AskAsync(
                "Restore this file?",
                $"\"{path}\" will be replaced with the copy from version {hash[..7]}.\n\n" +
                "Your history is not changed: the current version is still saved, and you can restore it the same way.",
                "Restore", "Cancel", "\uE777"))
        {
            return;
        }

        await Background(() => _repo.RestoreFileFromCommit(path, hash));
        await ReloadAsync();
        LogActivity($"Restored {path} from version {hash[..7]}");
        StatusText = $"Restored {path} from version {hash[..7]}. Save a version to keep it.";
        ShowToast($"Restored {System.IO.Path.GetFileName(path)}. Save a version to keep it.", ToastKind.Success);
        ShowTip("first-restore");
    });
    }

    // The button above the comparison ("Undo changes", "Restore file", "Remove", "Undo rename":
    // see FileAsset.UndoLabel). Always asks first, and any current copy goes to the Recycle Bin,
    // so a mis-click never loses work for good.
    [RelayCommand(CanExecute = nameof(HasSelectedFile))]
    private Task DiscardSelectedFileAsync()
    {
        var file = SelectedFile!;
        string path = file.FilePath, status = file.TrackStatus, name = Path.GetFileName(path);
        var (busy, title, what, done) = status switch
        {
            "Deleted" => ("Restoring file...", "Restore file?",
                          "The file comes back exactly as it was in the last saved version.",
                          $"Restored {name}."),
            "Added" => ("Removing file...", "Remove this new file?",
                        "It has never been saved in a version, so it will be removed from the folder " +
                        "(moved to the Recycle Bin, where you can still get it back).",
                        $"Removed {name}."),
            "Renamed" => ("Undoing rename...", "Undo the rename?",
                          "The file goes back to its old name, as in the last saved version. " +
                          "The current copy is moved to the Recycle Bin first, so you can still get it back.",
                          $"Undid the rename of {name}."),
            _ => ("Undoing changes...", "Undo your changes?",
                  "Your unsaved edits will be thrown away and the file goes back to the last saved version. " +
                  "The current copy is moved to the Recycle Bin first, so you can still get it back.",
                  $"Undid your changes to {name}.")
        };

        return RunBusyAsync(busy, async () =>
    {
        string confirm = status == "Deleted" ? "Restore" : file.UndoLabel;
        if (!await AskAsync(title, $"\"{path}\"\n\n{what}", confirm, "Cancel", file.UndoGlyph))
        {
            return;
        }

        string? movedTo = await Background(() => _repo.DiscardChanges(path));
        await ReloadAsync();
        if (status is "Added" or "Deleted" or "Renamed")
        {
            await RefreshTreeAsync();   // the file appeared or disappeared on disk
        }

        string where = movedTo switch
        {
            null => string.Empty,
            SafeDelete.RecycleBin => status == "Added" ? " It is in the Recycle Bin." : " The old copy is in the Recycle Bin.",
            _ => $" A copy of the old file was kept in {movedTo}."
        };
        LogActivity(done.Replace(name, path) + (movedTo is null ? string.Empty : $" (old copy: {movedTo})"));
        StatusText = done.Replace(name, path);
        ShowToast(done + where, ToastKind.Success, 5);
    });
    }

    // Full-size comparison with the last saved version (double-click a file or "Expand").
    [RelayCommand(CanExecute = nameof(HasSelectedFile))]
    private Task ViewChangesAsync()
    {
        return RunBusyAsync("Comparing with the last saved version...", async () =>
    {
        string path = SelectedFile!.FilePath;
        CurrentDiff = await Background(() => _repo.GetFileDiff(path));
        IsDiffOpen = true;
    });
    }

    [RelayCommand]
    private void CloseDiff()
    {
        IsDiffOpen = false;
    }

    // "Use suggestion" fills in the suggested message and unticks the files the
    // advisor suggests leaving out (very large heavy files), as long as something stays ticked.
    [RelayCommand(CanExecute = nameof(CanUseRepo))]
    private Task AcceptSuggestionAsync()
    {
        return RunBusyAsync("Applying AI suggestions...", async () =>
    {
        if (Suggestion is not { } suggestion)
        {
            return;
        }

        var staged = Changes.Where(f => f.IsStaged).ToList();
        var leaveOut = staged.Where(f => suggestion.LeaveOutPaths.Contains(f.FilePath)).ToList();
        if (leaveOut.Count == staged.Count)
        {
            leaveOut.Clear();   // never untick everything
        }

        foreach (var file in leaveOut)
        {
            string path = file.FilePath;
            await Background(() => _repo.Unstage(path));
        }
        if (leaveOut.Count > 0)
        {
            await ReloadAsync();   // rebuilds the suggestion for the files still ticked
        }

        suggestion = Suggestion ?? suggestion;
        CommitMessage = suggestion.Message;
        bool describe = suggestion.HasDetails && string.IsNullOrWhiteSpace(CommitDescription);
        if (describe)
        {
            CommitDescription = suggestion.DetailsText;   // never over the user's own words
        }
        IsSuggestionDismissed = true;

        string unticked = leaveOut.Count switch
        {
            0 => string.Empty,
            1 => $" and unticked {leaveOut[0].FileName}",
            _ => $" and unticked {leaveOut.Count} large files"
        };
        LogActivity($"AI suggestion accepted: \"{suggestion.Message}\"{unticked}");
        ShowToast($"{(describe ? "Message and description" : "Message")} filled in{unticked}. Check {(describe ? "them" : "it")}, then click Save version.", ToastKind.Success, 4);
    });
    }

    // "Write my own" puts the suggestion in the box as a starting point (only if the box
    // is empty) and leaves the ticked files alone. The view moves the keyboard focus to the box.
    [RelayCommand]
    private void EditSuggestionManually()
    {
        if (Suggestion is { } suggestion && string.IsNullOrWhiteSpace(CommitMessage))
        {
            CommitMessage = suggestion.Message;
        }

        IsSuggestionDismissed = true;
    }

    // ---------- helpers ----------

    // scanned: a scan the live check has just made (saves scanning the folder twice).
    private async Task ReloadAsync(List<FileAsset>? scanned = null)
    {
        string root = CurrentDirectory;
        var (files, history, branch, fingerprint, toCompare, edits) = await Background(() =>
        {
            var found = scanned ?? _repo.ScanWorkingDirectory();
            var versions = _repo.GetCommitHistory();
            return (found, versions, _repo.GetCurrentBranchName(), Fingerprint(root, found),
                    UseKnownInsights(root, found, versions.FirstOrDefault()?.Hash ?? string.Empty), EditTimes(root, found));
        });
        _liveFingerprint = fingerprint;   // what the list now shows (see MainDashboardViewModel.Live.cs)

        // Remember what was selected so a reload (e.g. after ticking a box) doesn't clear the inspector.
        string? selectedPath = SelectedFile?.FilePath;
        string? selectedHash = SelectedCommit?.Hash;
        string? selectedCommitFile = SelectedCommitFile?.FilePath;

        // Keep the advisor's verdicts for files that didn't change, so badges don't flicker.
        var previous = Changes.GroupBy(c => c.FilePath).ToDictionary(g => g.Key, g => g.First());
        foreach (var f in files)
        {
            if (previous.TryGetValue(f.FilePath, out var old) && old.SizeInBytes == f.SizeInBytes)
            {
                f.Classification = old.Classification;
            }
            if (old?.TrackStatus == f.TrackStatus && f.SizeInBytes > 0)
            {
                f.Insight ??= old.Insight;   // until the new comparison is ready, so nothing flickers
            }
        }

        Changes.Clear();
        foreach (var f in files)
        {
            Changes.Add(f);
        }

        // Mark the ends of the timeline so the connecting line stops at the first and last version.
        for (int i = 0; i < history.Count; i++)
        {
            history[i].IsLatest = i == 0;
            history[i].IsOldest = i == history.Count - 1;
        }
        History.Clear();
        foreach (var c in history)
        {
            History.Add(c);
        }
        RebuildHistoryView();   // the timeline (all versions, or one file's)

        SelectedFile = Changes.FirstOrDefault(f => f.FilePath == selectedPath);
        SelectedCommit = History.FirstOrDefault(c => c.Hash == selectedHash);
        SelectedCommitFile = CommitFiles.FirstOrDefault(f => f.FilePath == selectedCommitFile);

        BranchName = branch;
        OnPropertyChanged(nameof(StagedCount));
        OnPropertyChanged(nameof(HasChanges));
        OnPropertyChanged(nameof(HasHistory));
        OnPropertyChanged(nameof(LatestVersionHash));
        if (!IsBusy)
        {
            StatusText = $"{Changes.Count} changed file(s), {StagedCount} staged.";
        }

        LastScanText = $"Last scanned at {DateTime.Now:HH:mm}";

        // The Files page explains the selected item using the changes found by this scan.
        OnPropertyChanged(nameof(SelectedNodeChange));
        OnPropertyChanged(nameof(SelectedNodeStatus));
        OnPropertyChanged(nameof(SelectedNodeInfo));
        OnPropertyChanged(nameof(SelectedNodeHint));
        ShowNodeChangesCommand.NotifyCanExecuteChanged();

        TrackWork(edits, DateTime.Now);
        UpdateSuggestion();
        RefreshPeerList();   // "Get latest" vs "Download a copy" depends on this history
        UpdateContext();     // Home's "What next?", the unsaved count, temporary files
        _ = RefreshHistoryFilterAsync();
        _ = ClassifyChangesAsync(files, root);
        _ = CompareChangesAsync(toCompare, root);
    }

    // ---------- AI suggestions ----------

    private string _suggestionKey = string.Empty;

    // Rebuilt after every scan and whenever new verdicts arrive (the advice depends on them).
    // A dismissed card comes back only when the set of ticked files changes.
    private void UpdateSuggestion()
    {
        var staged = Changes.Where(c => c.IsStaged).ToList();
        string key = string.Join("|", staged.Select(f => $"{f.FilePath}:{f.TrackStatus}:{f.SizeInBytes}"));
        if (key != _suggestionKey)
        {
            _suggestionKey = key;
            IsSuggestionDismissed = false;
        }

        try
        {
            Suggestion = staged.Count == 0 ? null : _ai.SuggestCommit(staged);
        }
        catch (Exception)
        {
            Suggestion = null;
        }
    }

    // ---------- storage advisor ----------

    private int _classifyRun;
    private bool? _advisorAvailable;   // null = not known yet

    // Runs after every scan without blocking the UI: files show up at once and their Heavy/Light
    // verdicts fill in batch by batch. Opening a file for the first time can be slow (Windows'
    // antivirus checks it), but the engine caches verdicts for unchanged files, so rescans are quick.
    private async Task ClassifyChangesAsync(List<FileAsset> files, string root)
    {
        int run = ++_classifyRun;   // a newer scan makes this pass stop
        try
        {
            _advisorAvailable = await Background(() => _ai.IsModelLoaded);
            if (_advisorAvailable != true)
            {
                return;
            }

            foreach (var batch in files.Where(f => f.TrackStatus != "Deleted").Take(2000).Chunk(25))
            {
                if (run != _classifyRun)
                {
                    return;
                }

                var verdicts = await Background(() => batch.Select(f => SafeClassify(f, root)).ToArray());
                for (int i = 0; i < batch.Length; i++)
                {
                    batch[i].Classification = verdicts[i];
                }

                if (SelectedFile is { } selected && batch.Contains(selected))
                {
                    CheckFileRecommendation(selected.FilePath);
                }

                if (batch.Any(f => f.IsStaged))
                {
                    UpdateSuggestion();
                }
            }
        }
        catch (Exception)
        {
            // The advisor is a helper: it must never break scanning, staging or saving.
        }
    }

    private FileClassification? SafeClassify(FileAsset file, string root)
    {
        try
        {
            return _ai.ClassifyFile(Path.Combine(root, file.FilePath), file.SizeInBytes);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void LoadRecentRepositories()
    {
        RecentRepositories.Clear();
        foreach (var path in _recent.Load())
        {
            RecentRepositories.Add(path);
        }

        OnPropertyChanged(nameof(HasRecentRepositories));
        OnPropertyChanged(nameof(NextStep));
    }

    // Rebuilt on open/refresh and after a file action (not after every stage). Folders that were open
    // stay open, and the selection is kept, or moved to selectPath (where a renamed or moved item now is).
    private async Task RefreshTreeAsync(string? selectPath = null)
    {
        string root = CurrentDirectory;
        var paths = Changes.Select(c => c.FilePath).ToList();
        var nodes = await Background(() => Directory.Exists(root)
            ? FolderTreeBuilder.FromDirectory(root)
            : FolderTreeBuilder.FromPaths(paths));   // demo mode: folder isn't on disk

        var expanded = new HashSet<string>(AllNodes(WorkspaceTree).Where(n => n.IsExpanded).Select(n => n.RelativePath));
        string? select = selectPath ?? SelectedNode?.RelativePath;
        FolderNode? selected = null;
        foreach (var n in AllNodes(nodes))
        {
            // Open the folders the user had open, plus every folder above the item to select.
            n.IsExpanded = expanded.Contains(n.RelativePath) ||
                           (select != null && n.IsFolder && select.StartsWith(n.RelativePath + "/", StringComparison.Ordinal));
            if (n.RelativePath == select)
            {
                n.IsSelected = true;
                selected = n;
            }
        }

        WorkspaceTree.Clear();
        foreach (var n in nodes)
        {
            WorkspaceTree.Add(n);
        }
        SelectedNode = selected;
    }

    private static IEnumerable<FolderNode> AllNodes(IEnumerable<FolderNode> nodes) =>
        nodes.SelectMany(n => new[] { n }.Concat(AllNodes(n.Children)));

    // Runs work on a background thread (like Task.Run) so the window never freezes, but catches any
    // error ON that thread and re-throws it here, where RunBusyAsync handles it. Same behaviour as
    // Task.Run, except Visual Studio's debugger no longer pauses with "Exception User-Unhandled" for
    // errors we already handle (placeholder services, disk errors, the demo "!fail" hook).
    private static async Task<T> Background<T>(Func<T> work)
    {
        var (result, error) = await Task.Run(() =>
        {
            try
            {
                return (work(), (ExceptionDispatchInfo?)null);
            }
            catch (Exception ex)
            {
                return (default(T)!, ExceptionDispatchInfo.Capture(ex));
            }
        });
        error?.Throw();   // keeps the original stack trace
        return result;
    }

    private static Task Background(Action work)
    {
        return Background(() => { work(); return true; });
    }

    // Wraps every operation: busy flag on, friendly error message instead of a crash.
    private async Task RunBusyAsync(string message, Func<Task> work)
    {
        IsBusy = true;
        StatusText = message;
        try
        {
            await work();
            if (StatusText == message)
            {
                StatusText = $"{Changes.Count} changed file(s), {StagedCount} staged.";
            }
        }
        catch (Exception ex)
        {
            // Errors become a red toast and a log entry instead of a crash or a silent failure.
            // VentrailException messages are already plain language, so they are shown as they are.
            string text = ex is VentrailException ? ex.Message : $"Something went wrong: {ex.Message}";
            StatusText = text;
            ShowToast(text, ToastKind.Error);
            LogActivity($"Error: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }
}

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ventrail.Models;
using Ventrail.Services.Implementations;

namespace Ventrail.ViewModels;

/// <summary>
/// Help that depends on what changed inside the files and on how the work is going:
///  - Suggested messages that say what was edited ("Update report.docx: edit 3.2 Data collection").
///  - A reminder from the guide when a lot is unsaved, at a pause in the work.
///  - A warning when a change may be a mistake (a document lost most of its text, many files deleted).
/// Everything is worked out on this computer, always says why it appeared, and never blocks saving.
/// </summary>
public partial class MainDashboardViewModel
{
    /// <summary>Settings: reminders to save, and warnings about unusual changes.</summary>
    [ObservableProperty] private bool _showWorkAlerts = true;

    partial void OnShowWorkAlertsChanged(bool value)
    {
        if (!value && CurrentTip?.Id == SaveReminderId)
        {
            CurrentTip = null;
        }
        SaveSettings();
        RefreshWorkAlerts();
    }

    // ===================== What changed inside the files =====================

    private const int MaxFilesToCompare = 100;
    private const long MaxTableBytes = 5 * 1024 * 1024;       // spreadsheets and PDFs take longer to read
    private const long MaxCompareBytes = 25 * 1024 * 1024;

    // One comparison per copy of a file: the key changes when the file or the last version does.
    private readonly ConcurrentDictionary<string, (string Key, ChangeInsight Insight)> _insights = new();
    private int _insightRun;

    // Pictures have no text, new files have nothing to compare with, and temporary files don't matter.
    private static bool CanDescribe(FileAsset f) =>
        f.TrackStatus == "Modified" && f.SizeInBytes > 0 && !RepositoryManager.IsPicture(f.FilePath) && !JunkFileDetector.IsJunk(f.FilePath)
        && f.SizeInBytes <= (Path.GetExtension(f.FilePath).ToLowerInvariant() is ".xlsx" or ".csv" or ".pdf" ? MaxTableBytes : MaxCompareBytes);

    private static string InsightKey(string root, FileAsset f, string head) =>
        $"{root}|{head}|{f.SizeInBytes}|{LastWritten(root, f.FilePath)?.Ticks}";

    private static DateTime? LastWritten(string root, string path)
    {
        try
        {
            string full = Path.Combine(root, path);
            return File.Exists(full) ? File.GetLastWriteTime(full) : null;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    // Runs in the background as part of a scan: fills in what is known already, so ticking a box
    // doesn't compare anything again. Returns the files that still need comparing, with their keys.
    private List<(FileAsset File, string Key)> UseKnownInsights(string root, List<FileAsset> files, string head)
    {
        var toCompare = new List<(FileAsset, string)>();
        foreach (var f in files.Where(CanDescribe).Take(MaxFilesToCompare))
        {
            string key = InsightKey(root, f, head);
            if (_insights.TryGetValue(f.FilePath, out var known) && known.Key == key)
            {
                f.Insight = known.Insight;
            }
            else
            {
                toCompare.Add((f, key));
            }
        }
        return toCompare;
    }

    // After every scan, without blocking the window: one file at a time, so ticking and saving can
    // go in between. The message and the warnings fill in as the results arrive.
    private async Task CompareChangesAsync(List<(FileAsset File, string Key)> toCompare, string root)
    {
        int run = ++_insightRun;   // a newer scan makes this pass stop
        try
        {
            foreach (var (file, key) in toCompare)
            {
                var insight = await Background(() => SafeInsight(file, root));
                if (run != _insightRun)
                {
                    return;
                }
                file.Insight = insight;
                if (insight is null)
                {
                    continue;   // busy or unreadable: the next scan tries again
                }
                _insights[file.FilePath] = (key, insight);
                if (file.IsStaged)
                {
                    UpdateSuggestion();
                }
                if (insight.LostPercent > 0)
                {
                    RefreshWorkAlerts();
                }
            }
            if (toCompare.Count > 0)
            {
                RefreshWorkAlerts();
            }
        }
        catch (Exception)
        {
            // Descriptions are a helper: they must never break scanning or saving.
        }
    }

    private ChangeInsight? SafeInsight(FileAsset file, string root)
    {
        try
        {
            if (_repo.RepoPath != root)
            {
                return null;   // another folder is being opened
            }
            var insight = ChangeInsight.From(_repo.GetFileDiff(file.FilePath));
            return _repo.RepoPath == root ? insight : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ===================== Changes that may be a mistake =====================

    // Warnings the user answered with "That's fine", and how bad they were then.
    private readonly Dictionary<string, int> _acceptedWarnings = new();

    private static string WarningKey(UnusualChange w) => w.Kind == UnusualKind.ManyDeleted ? "deleted files" : w.FilePath;

    /// <summary>The most serious unusual change the user hasn't seen to yet (one at a time), or null.</summary>
    public UnusualChange? Warning => !ShowWorkAlerts ? null
        : UnusualChange.Find(Changes.Where(f => !JunkFileDetector.IsJunk(f.FilePath)))
            .FirstOrDefault(w => !_acceptedWarnings.TryGetValue(WarningKey(w), out int before)
                                 || (w.Kind == UnusualKind.ManyDeleted && w.Amount >= before * 2));

    public bool HasWarning => Warning is not null;

    private void RefreshWorkAlerts()
    {
        // An answer counts until the change is saved or undone.
        foreach (string key in _acceptedWarnings.Keys.ToList())
        {
            if (key == "deleted files" ? Changes.Count(c => c.TrackStatus == "Deleted") < UnusualChange.ManyDeletedFiles
                                       : Changes.All(c => c.FilePath != key))
            {
                _acceptedWarnings.Remove(key);
            }
        }
        OnPropertyChanged(nameof(Warning));
        OnPropertyChanged(nameof(HasWarning));
        OnPropertyChanged(nameof(IsSuggestionVisible));
        OnPropertyChanged(nameof(NextStep));
    }

    /// <summary>"That's fine": the change was meant.</summary>
    [RelayCommand]
    private void AcceptWarning()
    {
        if (Warning is { } w)
        {
            _acceptedWarnings[WarningKey(w)] = w.Amount;
            RefreshWorkAlerts();
        }
    }

    /// <summary>
    /// The warning's main button: shows the file's comparison (with its Undo changes button above it),
    /// or brings deleted files back.
    /// </summary>
    [RelayCommand]
    private Task CheckWarningAsync()
    {
        if (Warning is not { } w)
        {
            return Task.CompletedTask;
        }
        CurrentPage = AppPage.Staging;
        if (w.Kind != UnusualKind.ManyDeleted)
        {
            SelectedFile = Changes.FirstOrDefault(c => c.FilePath == w.FilePath);
            return Task.CompletedTask;
        }

        return RunBusyAsync("Bringing the files back...", async () =>
        {
            var deleted = Changes.Where(c => c.TrackStatus == "Deleted").Select(c => c.FilePath).ToList();
            if (!await AskAsync("Bring these files back?",
                    $"{Count(deleted.Count, "deleted file")} will come back exactly as they were in your last saved version. " +
                    "Nothing else in the folder changes.", "Bring them back", "Cancel", "\uE777"))
            {
                return;
            }
            foreach (string path in deleted)
            {
                await Background(() => _repo.DiscardChanges(path));
            }
            await ReloadAsync();
            await RefreshTreeAsync();
            LogActivity($"Brought back {Count(deleted.Count, "deleted file")}");
            ShowToast($"{Count(deleted.Count, "file")} brought back.", ToastKind.Success);
        });
    }

    // ===================== Reminders to save =====================

    private const string SaveReminderId = "save-reminder";

    private UnsavedWork? _work;                       // null = everything is saved
    private HashSet<string> _workFiles = new();       // the changes it is about
    private string _workVersion = string.Empty;       // the version they come after
    private DateTime _openedAt = DateTime.Now;
    private DateTime? _lastReminder;

    /// <summary>Raised with a reminder, so the window can get attention when another program is in front.</summary>
    public event EventHandler? AttentionNeeded;

    // A different folder is open.
    private void ResetWork()
    {
        _work = null;
        _workFiles.Clear();
        _acceptedWarnings.Clear();
        _lastReminder = null;
        _openedAt = DateTime.Now;
    }

    // Runs in the background as part of a scan: when the changed files were last written.
    private static (DateTime? Oldest, DateTime? Newest) EditTimes(string root, List<FileAsset> files)
    {
        var times = files.Where(f => !JunkFileDetector.IsJunk(f.FilePath)).Select(f => LastWritten(root, f.FilePath))
                         .OfType<DateTime>().ToList();
        return times.Count == 0 ? (null, null) : (times.Min(), times.Max());
    }

    // After every scan: since when has this work been unsaved, and when was the last edit?
    private void TrackWork((DateTime? Oldest, DateTime? Newest) edits, DateTime now)
    {
        var files = Changes.Where(c => !JunkFileDetector.IsJunk(c.FilePath)).ToList();
        if (files.Count == 0 || HasOnlyStarterFile)
        {
            _work = null;
            _workFiles.Clear();
            if (CurrentTip?.Id == SaveReminderId)
            {
                CurrentTip = null;   // saved: the reminder has done its job
            }
            return;
        }

        DateTime Between(DateTime time, DateTime from) => time > now ? now : time < from ? from : time;
        DateTime start = History.Count > 0 ? History[0].Timestamp : _openedAt;
        start = start > now ? now : start;
        string version = History.FirstOrDefault()?.Hash ?? string.Empty;
        var paths = files.Select(f => $"{f.TrackStatus}|{f.FilePath}").ToHashSet();

        if (_work is null || _workVersion != version)
        {
            // First seen now, or part of the work was just saved: go by the files' own times.
            _work = new UnsavedWork(Between(edits.Oldest ?? now, start), Between(edits.Newest ?? start, start), files.Count, 0);
        }
        else
        {
            // A newly deleted or copied file is an edit too, although its own time doesn't say so.
            DateTime last = paths.IsSubsetOf(_workFiles) ? Between(edits.Newest ?? start, start) : now;
            _work = _work with { LastEdit = last > _work.LastEdit ? last : _work.LastEdit, Files = files.Count };
        }
        _workFiles = paths;
        _workVersion = version;
    }

    /// <summary>What isn't saved yet, with the amount changed inside the files (null = all saved).</summary>
    public UnsavedWork? UnsavedWork => _work is null ? null
        : _work with { AmountChanged = Changes.Sum(c => c.Insight?.AmountChanged ?? 0) };

    /// <summary>
    /// Every half minute while a folder is watched: the guide suggests saving if a lot is unsaved and
    /// this is a good moment (see UnsavedWork). Returns true if it did.
    /// </summary>
    public bool CheckSaveReminder(DateTime now)
    {
        if (!ShowWorkAlerts || IsBusy || IsDialogOpen || IsTourOpen || IsTourOfferOpen || CurrentTip is not null
            || UnsavedWork is not { } work || HasWarning   // a warning comes first: don't suggest saving over it
            || !work.ShouldRemind(now, _openedAt, History.FirstOrDefault()?.Timestamp, _lastReminder))
        {
            return false;
        }

        _lastReminder = now;
        CurrentTip = new GuideTip(SaveReminderId, "Good moment to save?",
            work.Reason(now) + " Save a version now, and you can always come back to this point.",
            "changes", TipAction.OpenChanges, "Review and save");
        AttentionNeeded?.Invoke(this, EventArgs.Empty);
        return true;
    }
}

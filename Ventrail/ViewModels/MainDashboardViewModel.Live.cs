using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Ventrail.Models;
using Ventrail.Services.Implementations;

namespace Ventrail.ViewModels;

/// <summary>What the live indicator in the Changes header shows.</summary>
public enum LiveState
{
    Off,        // demo data, or the folder can't be watched: "Last scanned at ..." as before
    Watching,   // green dot: the list updates by itself
    Checking    // pulsing dot: a change was noticed and is being looked at
}

/// <summary>
/// Live Changes list: Ventrail watches the open folder and updates the list by itself.
///
/// Cost: nothing while the folder is idle, because Windows reports changes (no polling).
/// After a change, one Git status check runs (milliseconds for a normal folder); the list
/// is only rebuilt if what it would show is different. A slow safety check every 30 seconds
/// catches anything Windows didn't report (e.g. some network drives).
/// </summary>
public partial class MainDashboardViewModel
{
    private static readonly TimeSpan SafetyCheckEvery = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CheckingShownFor = TimeSpan.FromMilliseconds(600);

    private FolderWatcher? _watcher;
    private Timer? _safetyTimer;
    private string _liveFingerprint = string.Empty;   // what the list showed after the last reload
    private bool _liveRunning;
    private bool _livePending;                        // a change came in while busy: check afterwards

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveText), nameof(IsLive), nameof(IsLiveChecking), nameof(LiveTip))]
    private LiveState _liveState = LiveState.Off;

    /// <summary>When the list was last brought up to date (shown in the indicator's tooltip).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveTip))]
    private DateTime _lastLiveCheck;

    /// <summary>How many live checks rebuilt the list (the tests use this to see that idle checks don't).</summary>
    public int LiveUpdateCount { get; private set; }

    public bool IsLive => LiveState != LiveState.Off;
    public bool IsLiveChecking => LiveState == LiveState.Checking;

    public string LiveText => LiveState switch
    {
        LiveState.Checking => "Checking for changes...",
        LiveState.Watching => "Watching for changes",
        _ => LastScanText
    };

    public string LiveTip => LiveState == LiveState.Off
        ? "Click Scan for changes (F5) to look for changes made outside Ventrail."
        : "Ventrail updates this list by itself when files in the folder change" +
          (LastLiveCheck == default ? "." : $". Last checked at {LastLiveCheck:HH:mm:ss}.");

    partial void OnLastScanTextChanged(string value) => OnPropertyChanged(nameof(LiveText));

    /// <summary>Starts watching the open folder (stops watching the previous one).</summary>
    private void StartWatching()
    {
        StopWatching();
        string folder = CurrentDirectory;
        if (IsDemoMode || string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            return;   // demo data isn't on disk, so the indicator keeps "Last scanned at"
        }

        try
        {
            var watcher = new FolderWatcher(folder);
            watcher.Changed += (_, _) => OnUi(() => _ = CheckForChangesAsync(noticed: true));
            _watcher = watcher;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            LogActivity($"Can't watch this folder for changes ({ex.Message}). Use Scan for changes instead.");
            return;
        }

        _safetyTimer = new Timer(_ => OnUi(() =>
        {
            _ = CheckForChangesAsync(noticed: false);
            CheckSaveReminder(DateTime.Now);
        }), null, SafetyCheckEvery, SafetyCheckEvery);
        LiveState = LiveState.Watching;
    }

    private void StopWatching()
    {
        _watcher?.Dispose();
        _watcher = null;
        _safetyTimer?.Dispose();
        _safetyTimer = null;
        _livePending = false;
        LiveState = LiveState.Off;
    }

    /// <summary>Called when the window comes back to the front: a cheap check in case something changed meanwhile.</summary>
    public void OnWindowActivated()
    {
        if (IsLive)
        {
            _ = CheckForChangesAsync(noticed: false);
        }
    }

    // Runs on the UI thread (events from the watcher and timer come from background threads).
    private void OnUi(Action action)
    {
        if (_uiContext is null || SynchronizationContext.Current == _uiContext)
        {
            action();
        }
        else
        {
            _uiContext.Post(_ => action(), null);
        }
    }

    /// <summary>
    /// Looks for changes and updates the list only if it would look different. Waits (and runs
    /// once afterwards) while an operation or a question is in progress, so nothing jumps around.
    /// noticed: the watcher saw a change, so the indicator shows "Checking...". The quiet checks
    /// (every 30 s, window brought to the front) only show it if they actually find something.
    /// </summary>
    public async Task CheckForChangesAsync(bool noticed = true)
    {
        if (!IsLive || !HasRepo)
        {
            return;
        }
        if (_liveRunning || IsBusy || IsDialogOpen)
        {
            _livePending = true;
            return;
        }

        _liveRunning = true;
        if (noticed)
        {
            LiveState = LiveState.Checking;
        }
        DateTime started = DateTime.Now;
        string root = CurrentDirectory;
        try
        {
            var (files, fingerprint) = await Background(() =>
            {
                var found = _repo.ScanWorkingDirectory();
                return (found, Fingerprint(root, found));
            });

            if (root == CurrentDirectory && fingerprint != _liveFingerprint)
            {
                if (IsBusy || IsDialogOpen)
                {
                    _livePending = true;   // something started meanwhile: look again when it's done
                }
                else
                {
                    LiveState = LiveState.Checking;
                    var before = new HashSet<string>(Changes.Select(c => c.FilePath));
                    await ReloadAsync(files);
                    LiveUpdateCount++;
                    // New or removed files also change the Files page's folder tree.
                    if (!before.SetEquals(files.Select(f => f.FilePath)))
                    {
                        await RefreshTreeAsync();
                    }
                }
            }
            LastLiveCheck = DateTime.Now;
        }
        catch (Exception ex)
        {
            // A file can be half-written or locked mid-check: say nothing, the next change tries again.
            System.Diagnostics.Debug.WriteLine($"Live check failed: {ex.Message}");
        }
        finally
        {
            _liveRunning = false;
        }

        // Leave "Checking..." up long enough to be seen, then back to the green dot.
        TimeSpan shown = DateTime.Now - started;
        if (LiveState == LiveState.Checking && shown < CheckingShownFor && _uiContext is not null)
        {
            await Task.Delay(CheckingShownFor - shown);
        }
        if (LiveState == LiveState.Checking)
        {
            LiveState = LiveState.Watching;
        }

        if (_livePending && !IsBusy && !IsDialogOpen)
        {
            _livePending = false;
            await CheckForChangesAsync(noticed: false);
        }
    }

    // When an operation or a question finishes, run the check that was waiting for it.
    partial void OnIsBusyChanged(bool value) => RunPendingCheck();

    private void RunPendingCheck()
    {
        if (_livePending && !IsBusy && !IsDialogOpen && !_liveRunning)
        {
            _livePending = false;
            OnUi(() => _ = CheckForChangesAsync(noticed: false));
        }
    }

    /// <summary>
    /// Everything the Changes list shows, in one string: each changed file's path, status, size,
    /// tick and last-saved time. Two equal fingerprints mean the list would look the same.
    /// </summary>
    private static string Fingerprint(string root, IEnumerable<FileAsset> files)
    {
        var sb = new StringBuilder();
        foreach (var f in files.OrderBy(f => f.FilePath, StringComparer.Ordinal))
        {
            long written = 0;
            try
            {
                string full = Path.Combine(root, f.FilePath);
                if (File.Exists(full))
                {
                    written = File.GetLastWriteTimeUtc(full).Ticks;   // same size, new content
                }
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
            {
                // unreadable path: compare the rest
            }
            sb.Append(f.FilePath).Append('|').Append(f.TrackStatus).Append('|').Append(f.SizeInBytes)
              .Append('|').Append(f.IsStaged ? '1' : '0').Append('|').Append(written).Append('\n');
        }
        return sb.ToString();
    }
}

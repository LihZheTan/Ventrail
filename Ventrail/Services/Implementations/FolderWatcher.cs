using System;
using System.IO;
using System.Threading;

namespace Ventrail.Services.Implementations;

/// <summary>
/// Tells Ventrail when something in the open folder changes, so the Changes list can update by
/// itself. Windows reports each change (no polling), so an idle folder costs nothing.
///
/// Changes are grouped: one <see cref="Changed"/> fires once the folder has been quiet for
/// <see cref="QuietTime"/>, or at least every <see cref="MaxWait"/> while files keep changing
/// (e.g. a big copy), never once per file. Git's own housekeeping inside .git is ignored, except
/// HEAD, the index and branch tips, which move when versions are saved outside Ventrail.
/// </summary>
public sealed class FolderWatcher : IDisposable
{
    public static readonly TimeSpan QuietTime = TimeSpan.FromMilliseconds(400);
    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(2);

    private readonly FileSystemWatcher _watcher;
    private readonly Timer _timer;
    private readonly object _gate = new();
    private DateTime _firstPending = DateTime.MinValue;   // when the oldest unreported change happened
    private bool _disposed;

    /// <summary>Raised on a background thread, after a burst of changes has settled.</summary>
    public event EventHandler? Changed;

    public string Folder { get; }

    public FolderWatcher(string folder)
    {
        Folder = folder;
        _timer = new Timer(_ => Fire(), null, Timeout.Infinite, Timeout.Infinite);
        _watcher = new FileSystemWatcher(folder)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
                           NotifyFilters.LastWrite | NotifyFilters.Size,
            InternalBufferSize = 64 * 1024   // room for big bursts before Windows drops events
        };
        _watcher.Changed += OnEvent;
        _watcher.Created += OnEvent;
        _watcher.Deleted += OnEvent;
        _watcher.Renamed += OnEvent;
        // Too many changes at once: Windows dropped some, so just check everything.
        _watcher.Error += (_, _) => Poke();
        _watcher.EnableRaisingEvents = true;
    }

    /// <summary>True if a change at this path (relative to the folder) should trigger a check.</summary>
    public static bool Matters(string relativePath)
    {
        string p = relativePath.Replace('\\', '/');
        if (!p.StartsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (p.Length > 4 && p[4] != '/')
        {
            return true;   // ".gitignore", ".gitattributes": ordinary files
        }
        // Inside .git: only what changes the list (ticks, saved versions), not objects, logs or locks.
        return p.Equals(".git/HEAD", StringComparison.OrdinalIgnoreCase) ||
               p.Equals(".git/index", StringComparison.OrdinalIgnoreCase) ||
               (p.StartsWith(".git/refs/heads/", StringComparison.OrdinalIgnoreCase) &&
                !p.EndsWith(".lock", StringComparison.OrdinalIgnoreCase));
    }

    private void OnEvent(object sender, FileSystemEventArgs e)
    {
        string relative = e.Name ?? string.Empty;
        if (Matters(relative) || (e is RenamedEventArgs r && Matters(r.OldName ?? string.Empty)))
        {
            Poke();
        }
    }

    // Restart the quiet-time countdown, but don't let a steady stream of changes put it off forever.
    private void Poke()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            DateTime now = DateTime.UtcNow;
            if (_firstPending == DateTime.MinValue)
            {
                _firstPending = now;
            }
            TimeSpan waited = now - _firstPending;
            TimeSpan due = waited + QuietTime >= MaxWait ? MaxWait - waited : QuietTime;
            _timer.Change(due < TimeSpan.Zero ? TimeSpan.Zero : due, Timeout.InfiniteTimeSpan);
        }
    }

    private void Fire()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _firstPending = DateTime.MinValue;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
        }
        _watcher.EnableRaisingEvents = false;
        _watcher.Dispose();
        _timer.Dispose();
    }
}

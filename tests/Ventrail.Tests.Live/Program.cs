using System.IO;
using Ventrail.Models;
using Ventrail.Services.Contracts;
using Ventrail.Services.Implementations;
using Ventrail.Services.Mock;
using Ventrail.ViewModels;

// Live Changes list: the folder watcher (which changes count, grouping bursts, ignoring Git's own
// housekeeping) and the ViewModel's live check (updates by itself, only rebuilds the list when it
// would look different, waits while busy). Uses real folders and repositories in a temp folder.

int pass = 0, fail = 0;
void Check(string name, bool ok, string detail = "")
{
    if (ok) pass++; else fail++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name} {detail}");
}
async Task<bool> WaitFor(Func<bool> cond, int ms = 6000)
{
    for (int waited = 0; waited < ms && !cond(); waited += 50)
    {
        await Task.Delay(50);
    }
    return cond();
}

MainDashboardViewModel NewVm(IRepositoryManager repo, bool demo = false) =>
    new(repo, new IntelligentStorageEngine(@"C:\nope.zip"), new MockNetworkNodeCoordinator(), new SpecializedFileHandler(),
        new InMemoryRecentRepositoryStore(), demo, new InMemoryAppSettingsStore(new AppSettings { HasSeenTour = true }));

string temp = Path.Combine(Path.GetTempPath(), "ventrail-live-" + Guid.NewGuid().ToString("N")[..6]);
Directory.CreateDirectory(temp);
try
{
    // ===================== Which changes count =====================
    Console.WriteLine("--- which changes count ---");
    Check("a file in the folder", FolderWatcher.Matters("notes/todo.md"));
    Check(".gitignore and .github are ordinary files", FolderWatcher.Matters(".gitignore") && FolderWatcher.Matters(".github/ci.yml"));
    Check("Git's index, HEAD and branch tips", FolderWatcher.Matters(".git/index") && FolderWatcher.Matters(@".git\HEAD")
                                                && FolderWatcher.Matters(".git/refs/heads/main"));
    Check("not Git's objects, logs or lock files",
          !FolderWatcher.Matters(".git/objects/ab/cdef") && !FolderWatcher.Matters(".git/logs/HEAD")
          && !FolderWatcher.Matters(".git/index.lock") && !FolderWatcher.Matters(".git/refs/heads/main.lock")
          && !FolderWatcher.Matters(".git"));

    // ===================== The watcher =====================
    Console.WriteLine("--- watcher ---");
    string plain = Path.Combine(temp, "plain");
    Directory.CreateDirectory(Path.Combine(plain, ".git", "objects"));
    int events = 0;
    using (var watcher = new FolderWatcher(plain))
    {
        watcher.Changed += (_, _) => Interlocked.Increment(ref events);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        File.WriteAllText(Path.Combine(plain, "a.txt"), "hello");
        bool seen = await WaitFor(() => Volatile.Read(ref events) > 0, 3000);
        Check("a new file is reported", seen);
        Check("  ...within a second", clock.ElapsedMilliseconds < 1000, $"{clock.ElapsedMilliseconds} ms");

        await Task.Delay(800);
        Interlocked.Exchange(ref events, 0);
        for (int i = 0; i < 60; i++)
        {
            File.WriteAllText(Path.Combine(plain, $"burst{i}.txt"), new string('x', i));
        }
        await Task.Delay(1500);
        int burst = Volatile.Read(ref events);
        Check("60 files at once -> one or two reports, not 60", burst is >= 1 and <= 2, $"{burst} report(s)");

        Interlocked.Exchange(ref events, 0);
        var stream = new CancellationTokenSource();
        var steady = Task.Run(async () =>
        {
            for (int i = 0; !stream.IsCancellationRequested; i++)
            {
                File.WriteAllText(Path.Combine(plain, "growing.log"), new string('y', i));
                await Task.Delay(100);
            }
        });
        bool reportedDuring = await WaitFor(() => Volatile.Read(ref events) > 0, 3500);
        stream.Cancel();
        await steady;
        Check("a file changing non-stop is still reported (at most every 2 s)", reportedDuring);

        await Task.Delay(800);
        Interlocked.Exchange(ref events, 0);
        File.WriteAllText(Path.Combine(plain, ".git", "objects", "pack1"), "git housekeeping");
        await Task.Delay(1200);
        Check("Git's own housekeeping is ignored", Volatile.Read(ref events) == 0, $"{events} report(s)");
    }
    Interlocked.Exchange(ref events, 0);
    File.WriteAllText(Path.Combine(plain, "after.txt"), "x");
    await Task.Delay(1000);
    Check("after Dispose: no more reports", Volatile.Read(ref events) == 0);

    // ===================== Live Changes list =====================
    Console.WriteLine("--- live Changes list ---");
    string root = Path.Combine(temp, "Thesis");
    Directory.CreateDirectory(root);
    File.WriteAllText(Path.Combine(root, "notes.md"), "first draft");
    var rm = new RepositoryManager();
    rm.InitRepository(root);
    rm.StageAll();
    rm.Commit("First version", "Tester");

    var vm = NewVm(rm);
    await vm.InitializeDashboardAsync(root);
    Check("opening a real folder starts watching", vm.IsLive && vm.LiveState == LiveState.Watching && vm.LiveText == "Watching for changes");
    Check("  ...nothing to save yet", vm.Changes.Count == 0);

    int updates = vm.LiveUpdateCount;
    File.WriteAllText(Path.Combine(root, "chapter1.md"), "Introduction");
    Check("a new file appears in Changes by itself", await WaitFor(() => vm.Changes.Any(c => c.FilePath == "chapter1.md")));
    Check("  ...counted as a live update", vm.LiveUpdateCount > updates);
    Check("  ...and the Files page tree has it too", await WaitFor(() => vm.WorkspaceTree.Any(n => n.Name == "chapter1.md")));

    File.WriteAllText(Path.Combine(root, "notes.md"), "second draft");
    Check("an edited file shows as changed", await WaitFor(() => vm.Changes.Any(c => c.FilePath == "notes.md")));
    await WaitFor(() => vm.LiveState == LiveState.Watching);

    updates = vm.LiveUpdateCount;
    File.WriteAllText(Path.Combine(root, "notes.md"), "third  draft");   // same length as before
    Check("an edit that keeps the same size is noticed", await WaitFor(() => vm.LiveUpdateCount > updates));

    await Task.Delay(1500);
    updates = vm.LiveUpdateCount;
    await vm.CheckForChangesAsync(noticed: false);
    await vm.CheckForChangesAsync(noticed: false);
    Check("checking an unchanged folder doesn't rebuild the list", vm.LiveUpdateCount == updates);
    Check("  ...and the last-checked time is shown in the tooltip", vm.LiveTip.Contains("Last checked at"));

    var chapter = vm.Changes.First(c => c.FilePath == "chapter1.md");
    chapter.IsStaged = true;
    await vm.ToggleStageCommand.ExecuteAsync(chapter);
    await Task.Delay(1500);   // the tick changes Git's index, which the watcher sees
    Check("ticking a file doesn't cause an extra rebuild", vm.LiveUpdateCount == updates, $"{vm.LiveUpdateCount - updates} extra");
    Check("  ...and the tick is kept", vm.Changes.First(c => c.FilePath == "chapter1.md").IsStaged);

    File.WriteAllText(Path.Combine(root, "scratch.txt"), "temporary");
    await WaitFor(() => vm.Changes.Any(c => c.FilePath == "scratch.txt"));
    File.Delete(Path.Combine(root, "scratch.txt"));
    Check("a new file that is deleted again disappears from Changes", await WaitFor(() => vm.Changes.All(c => c.FilePath != "scratch.txt")));

    vm.IsBusy = true;   // e.g. saving a version
    File.WriteAllText(Path.Combine(root, "while-busy.txt"), "x");
    await Task.Delay(1500);
    Check("while busy, the list is left alone", vm.Changes.All(c => c.FilePath != "while-busy.txt"));
    vm.IsBusy = false;
    Check("  ...and updated straight after", await WaitFor(() => vm.Changes.Any(c => c.FilePath == "while-busy.txt"), 3000));

    vm.IsDialogOpen = true;   // a question is on screen
    File.WriteAllText(Path.Combine(root, "while-asking.txt"), "x");
    await Task.Delay(1500);
    Check("while a question is open, the list is left alone", vm.Changes.All(c => c.FilePath != "while-asking.txt"));
    vm.IsDialogOpen = false;
    Check("  ...and updated once it closes", await WaitFor(() => vm.Changes.Any(c => c.FilePath == "while-asking.txt"), 3000));

    // Another folder: the old one is no longer watched.
    string other = Path.Combine(temp, "Other");
    Directory.CreateDirectory(other);
    await vm.InitializeDashboardAsync(other);
    await WaitFor(() => vm.LiveState == LiveState.Watching);
    File.WriteAllText(Path.Combine(root, "old-folder.txt"), "x");
    await Task.Delay(1500);
    Check("after switching folders, the old folder is not watched", vm.Changes.All(c => c.FilePath != "old-folder.txt"));
    File.WriteAllText(Path.Combine(other, "new-folder.txt"), "x");
    Check("  ...the new one is", await WaitFor(() => vm.Changes.Any(c => c.FilePath == "new-folder.txt")));

    // Demo data isn't on disk: no watching, the header keeps "Last scanned at".
    var demo = NewVm(new MockRepositoryManager(), demo: true);
    await demo.InitializeDashboardAsync(@"C:\Demo\Thesis");
    Check("demo data: not watched, shows when it was last scanned",
          !demo.IsLive && demo.LiveText.StartsWith("Last scanned at"), demo.LiveText);
    await demo.CheckForChangesAsync();
    Check("  ...and a check does nothing", demo.LiveUpdateCount == 0);
}
finally
{
    try
    {
        foreach (var f in Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(f, FileAttributes.Normal);   // Git makes some files read-only
        }
        Directory.Delete(temp, true);
    }
    catch (Exception)
    {
        // a watcher may still hold the folder for a moment; the temp folder is cleaned up by Windows later
    }
}

Console.WriteLine($"{pass} passed, {fail} failed.");
return fail == 0 ? 0 : 1;

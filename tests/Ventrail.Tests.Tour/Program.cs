using System.IO;
using Ventrail.Models;
using Ventrail.Services.Contracts;
using Ventrail.Services.Implementations;
using Ventrail.Services.Mock;
using Ventrail.ViewModels;

// Welcome tour (offered on first start, can be skipped, restarted from Settings) and the Settings
// page (saved between sessions). The last part deletes one tiny test file to the Recycle Bin.

int pass = 0, fail = 0;
void Check(string name, bool ok, string detail = "")
{
    if (ok)
    {
        pass++;
    }
    else
    {
        fail++;
    }

    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name} {detail}");
}
async Task WaitFor(Func<bool> cond)
{
    for (int i = 0; i < 100 && !cond(); i++)
    {
        await Task.Delay(50);
    }
}

MainDashboardViewModel NewVm(IAppSettingsStore store, IRepositoryManager? repo = null, IRecentRepositoryStore? recent = null) =>
    new(repo ?? new MockRepositoryManager(), new IntelligentStorageEngine(@"C:\nope.zip"), new MockNetworkNodeCoordinator(),
        new SpecializedFileHandler(), recent ?? new InMemoryRecentRepositoryStore(), true, store);

string temp = Path.Combine(Path.GetTempPath(), "ventrail-tour-" + Guid.NewGuid().ToString("N")[..6]);
Directory.CreateDirectory(temp);
try
{
    // ===================== Settings file =====================
    Console.WriteLine("--- settings file ---");
    string file = Path.Combine(temp, "sub", "preferences.json");
    var json = new JsonAppSettingsStore(file);
    var d = json.Load();
    Check("no file -> defaults", !d.HasSeenTour && !d.ReopenLastRepository && d.ConfirmBeforeDelete
                                 && d.ShowHoverTips && d.NotificationSeconds == 4);
    json.Save(new AppSettings { HasSeenTour = true, ReopenLastRepository = true, ConfirmBeforeDelete = false,
                                ShowHoverTips = false, NotificationSeconds = 8 });
    var back = new JsonAppSettingsStore(file).Load();
    Check("saved and read back (folder created)", back.HasSeenTour && back.ReopenLastRepository && !back.ConfirmBeforeDelete
                                                  && !back.ShowHoverTips && back.NotificationSeconds == 8);
    File.WriteAllText(file, "{ this is not json");
    Check("damaged file -> defaults, no crash", json.Load().ConfirmBeforeDelete && !json.Load().HasSeenTour);
    File.WriteAllText(file, "{\"NotificationSeconds\": 999}");
    Check("silly notification time is kept sensible", json.Load().NotificationSeconds == 30);
    Check("missing keys keep their defaults", json.Load().ShowHoverTips && json.Load().ConfirmBeforeDelete);

    // ===================== First start: the tour offer =====================
    Console.WriteLine("--- first start ---");
    var store = new InMemoryAppSettingsStore();
    var vm = NewVm(store);
    Check("nothing shown before the window asks", !vm.IsTourOfferOpen && !vm.IsTourOpen);
    vm.OfferTourIfFirstRun();
    Check("first start -> 'New to Ventrail?' card", vm.IsTourOfferOpen);
    vm.SkipTourOfferCommand.Execute(null);
    Check("Skip for now closes it", !vm.IsTourOfferOpen && !vm.IsTourOpen);
    Check("  ...and says where to find the tour", vm.IsToastVisible && vm.ToastMessage.Contains("Settings"));
    Check("  ...and is remembered", store.Load().HasSeenTour);
    var vm2 = NewVm(store);
    vm2.OfferTourIfFirstRun();
    Check("next start -> not offered again", !vm2.IsTourOfferOpen);

    var escStore = new InMemoryAppSettingsStore();
    var vmEsc = NewVm(escStore);
    vmEsc.OfferTourIfFirstRun();
    vmEsc.CancelDialogCommand.Execute(null);   // Esc
    Check("Esc on the offer = skip", !vmEsc.IsTourOfferOpen && escStore.Load().HasSeenTour);

    // ===================== The tour =====================
    Console.WriteLine("--- tour ---");
    var tourStore = new InMemoryAppSettingsStore();
    var t = NewVm(tourStore);
    t.OfferTourIfFirstRun();
    t.StartTourCommand.Execute(null);
    int steps = t.TourSteps.Count;
    Check("Show me around -> tour starts at step 1", t.IsTourOpen && !t.IsTourOfferOpen && t.TourIndex == 0);
    Check("  ...counts the steps", t.TourProgressText == $"1 of {steps}", t.TourProgressText);
    Check("  ...remembered even if the app closes mid-tour", tourStore.Load().HasSeenTour);
    Check("first step explains Git, in the middle of the window",
          t.CurrentTourStep.Target == "" && t.CurrentTourStep.Text.Contains("Git"));
    Check("no Back on the first step", t.IsFirstTourStep && t.TourNextText == "Next");
    t.PreviousTourStepCommand.Execute(null);
    Check("Back on the first step does nothing", t.TourIndex == 0);

    var expected = new[] { "repository", "changes", "history", "files", "network", "settings" };
    var targets = t.TourSteps.Skip(1).Select(s => s.Target).ToArray();
    Check("tour points at the repository card, every page and Settings", targets.SequenceEqual(expected),
          string.Join(",", targets));
    Check("every step has a title and some text", t.TourSteps.All(s => s.Title.Length > 0 && s.Text.Length > 40));
    Check("a short tour (at most 8 steps)", steps <= 8, $"{steps}");

    // The guide has a different pose on every card, and each picture is in the app.
    var poses = t.TourSteps.Select(s => s.Pose).ToArray();
    Check("every step has its own pose", poses.All(p => p.Length > 0) && poses.Distinct().Count() == steps,
          string.Join(",", poses));
    Check("  ...as a pack URI the window can bind to",
          t.CurrentTourStep.PoseImage == "pack://application:,,,/Ventrail;component/Assets/Mascot/explain.png",
          t.CurrentTourStep.PoseImage);
    string? assets = null;
    for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null && assets is null; dir = dir.Parent)
    {
        string candidate = Path.Combine(dir.FullName, "Ventrail", "Assets", "Mascot");
        if (Directory.Exists(candidate)) assets = candidate;
    }
    var missing = poses.Concat(new[] { "wave", "peek" })   // welcome card and Settings page
                       .Where(p => assets is null || !File.Exists(Path.Combine(assets, p + ".png"))).ToArray();
    Check("  ...and every picture exists (plus wave and peek)", assets is not null && missing.Length == 0,
          string.Join(",", missing));

    t.NextTourStepCommand.Execute(null);
    Check("Next -> step 2", t.TourIndex == 1 && t.CurrentTourStep.Target == "repository" && !t.IsFirstTourStep);
    t.PreviousTourStepCommand.Execute(null);
    Check("Back -> step 1", t.TourIndex == 0);
    for (int i = 0; i < steps - 1; i++)
    {
        t.NextTourStepCommand.Execute(null);
    }
    Check("last step: 'Done' instead of Next", t.IsLastTourStep && t.TourNextText == "Done"
                                               && t.TourProgressText == $"{steps} of {steps}");
    t.NextTourStepCommand.Execute(null);
    Check("Done closes the tour", !t.IsTourOpen);
    Check("  ...with a cheerful note", t.IsToastVisible && t.ToastMessage.Contains("finished"));

    t.StartTourCommand.Execute(null);
    Check("Settings 'Start the tour' starts over from step 1", t.IsTourOpen && t.TourIndex == 0);
    t.NextTourStepCommand.Execute(null);
    t.NextTourStepCommand.Execute(null);
    t.CancelDialogCommand.Execute(null);   // Esc
    Check("Esc part-way = skip tour", !t.IsTourOpen);
    t.StartTourCommand.Execute(null);
    t.EndTourCommand.Execute(null);
    Check("'Skip tour' button closes it", !t.IsTourOpen);
    t.StartTourCommand.Execute(null);
    Check("restarting resets to step 1", t.TourIndex == 0);
    t.EndTourCommand.Execute(null);

    // ===================== Settings page =====================
    Console.WriteLine("--- settings page ---");
    var sStore = new InMemoryAppSettingsStore(new AppSettings { HasSeenTour = true });
    var s = NewVm(sStore);
    s.NavigateToSettingsCommand.Execute(null);
    Check("sidebar 'Settings' opens the Settings page", s.CurrentPage == AppPage.Settings);
    Check("loading the settings doesn't write them back", sStore.SaveCount == 0);
    s.ReopenLastRepository = true;
    s.ConfirmBeforeDelete = false;
    s.ShowHoverTips = false;
    s.NotificationSeconds = 8;
    var saved = sStore.Load();
    Check("each change is saved straight away", saved.ReopenLastRepository && !saved.ConfirmBeforeDelete
                                                && !saved.ShowHoverTips && saved.NotificationSeconds == 8 && sStore.SaveCount == 4);
    Check("  ...without forgetting the tour was seen", saved.HasSeenTour);
    var s2 = NewVm(sStore);
    Check("a new session starts with the saved choices", s2.ReopenLastRepository && !s2.ConfirmBeforeDelete
                                                         && !s2.ShowHoverTips && s2.NotificationSeconds == 8);

    var reset = s.ResetSettingsCommand.ExecuteAsync(null);
    await WaitFor(() => s.IsDialogOpen);
    Check("Reset asks first", s.IsDialogOpen && s.DialogTitle == "Reset settings?");
    s.CancelDialogCommand.Execute(null);
    await reset;
    Check("  ...Cancel keeps everything", !s.ConfirmBeforeDelete && s.NotificationSeconds == 8);
    reset = s.ResetSettingsCommand.ExecuteAsync(null);
    await WaitFor(() => s.IsDialogOpen);
    s.ConfirmDialogCommand.Execute(null);
    await reset;
    saved = sStore.Load();
    Check("  ...Reset puts the defaults back and saves them", !s.ReopenLastRepository && s.ConfirmBeforeDelete && s.ShowHoverTips
                                                           && s.NotificationSeconds == 4 && saved.ConfirmBeforeDelete && saved.NotificationSeconds == 4);
    Check("  ...but doesn't offer the tour again", saved.HasSeenTour);

    // Reopen the last repository at startup
    var off = NewVm(new InMemoryAppSettingsStore());
    Check("reopen off -> start on Home", off.RepositoryToReopen is null);
    var on = NewVm(new InMemoryAppSettingsStore(new AppSettings { ReopenLastRepository = true }));
    Check("reopen on -> the most recent repository", on.RepositoryToReopen == @"C:\Demo\Thesis", on.RepositoryToReopen ?? "null");
    var empty = NewVm(new InMemoryAppSettingsStore(new AppSettings { ReopenLastRepository = true }),
                      recent: new JsonRecentRepositoryStore(Path.Combine(temp, "no-recent.json")));
    Check("reopen on but nothing opened yet -> Home", empty.RepositoryToReopen is null);

    // Notification time
    var quick = NewVm(new InMemoryAppSettingsStore(new AppSettings { NotificationSeconds = 3 }));
    quick.ShowToast("hello");
    await Task.Delay(3400);
    Check("short notifications hide after about 3 seconds", !quick.IsToastVisible);
    var slow = NewVm(new InMemoryAppSettingsStore(new AppSettings { NotificationSeconds = 8 }));
    slow.ShowToast("hello");
    await Task.Delay(4500);
    Check("long notifications are still showing after 4 seconds", slow.IsToastVisible);

    // ===================== "Ask before deleting" off (real repository) =====================
    Console.WriteLine("--- ask before deleting ---");
    string repoRoot = Path.Combine(temp, "repo");
    Directory.CreateDirectory(repoRoot);
    var rm = new RepositoryManager();
    rm.InitRepository(repoRoot);
    File.WriteAllText(Path.Combine(repoRoot, "kept.txt"), "saved\n");
    File.WriteAllText(Path.Combine(repoRoot, "old.txt"), "saved\n");
    rm.StageAll();
    rm.Commit("First", "Tester");
    File.WriteAllText(Path.Combine(repoRoot, "draft.txt"), "never saved\n");

    var noAsk = NewVm(new InMemoryAppSettingsStore(new AppSettings { HasSeenTour = true, ConfirmBeforeDelete = false }), rm);
    await noAsk.InitializeDashboardAsync(repoRoot);
    FolderNode? Node(string path) => noAsk.WorkspaceTree.FirstOrDefault(n => n.RelativePath == path);

    noAsk.SelectedNode = Node("old.txt");
    await noAsk.DeleteNodeCommand.ExecuteAsync(null);
    Check("off: a saved, unchanged file is deleted without asking",
          !noAsk.IsDialogOpen && !File.Exists(Path.Combine(repoRoot, "old.txt")));

    noAsk.SelectedNode = Node("draft.txt");
    var del = noAsk.DeleteNodeCommand.ExecuteAsync(null);
    await WaitFor(() => noAsk.IsDialogOpen);
    Check("off: still asks for a file that was never saved", noAsk.IsDialogOpen && noAsk.DialogMessage.Contains("only copy"));
    noAsk.CancelDialogCommand.Execute(null);
    await del;
    Check("  ...and Cancel keeps it", File.Exists(Path.Combine(repoRoot, "draft.txt")));

    var ask = NewVm(new InMemoryAppSettingsStore(new AppSettings { HasSeenTour = true }), rm);
    await ask.InitializeDashboardAsync(repoRoot);
    ask.SelectedNode = ask.WorkspaceTree.FirstOrDefault(n => n.RelativePath == "kept.txt");
    del = ask.DeleteNodeCommand.ExecuteAsync(null);
    await WaitFor(() => ask.IsDialogOpen);
    Check("on (default): asks even for a saved file", ask.IsDialogOpen);
    ask.CancelDialogCommand.Execute(null);
    await del;
    Check("  ...Cancel keeps it", File.Exists(Path.Combine(repoRoot, "kept.txt")));
}
catch (Exception ex)
{
    Check("no unexpected exception", false, ex.ToString());
}
finally
{
    try
    {
        foreach (var f in Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(f, FileAttributes.Normal);   // Git marks some files read-only
        }
        Directory.Delete(temp, true);
    }
    catch (Exception) { }
}

Console.WriteLine($"{pass} passed, {fail} failed.");
return fail == 0 ? 0 : 1;

using System.IO;
using Ventrail.Models;
using Ventrail.Services.Contracts;
using Ventrail.Services.Implementations;
using Ventrail.Services.Mock;
using Ventrail.ViewModels;

// The progress card on Home and the guide's cheers: levels, streaks, this week, badges (all worked
// out from the saved versions), when the guide cheers and when it stays quiet, and the setting.

int pass = 0, fail = 0;
void Check(string name, bool ok, string detail = "")
{
    if (ok) pass++; else fail++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name} {detail}");
}

// Wednesday, so there are days before and after it in the same week.
var now = new DateTime(2026, 12, 23, 15, 0, 0);
CommitNode V(int daysAgo, string description = "", int parents = 1) => new()
{
    Hash = Guid.NewGuid().ToString("N"), Message = "v", Description = description, Timestamp = now.AddDays(-daysAgo),
    ParentHashes = Enumerable.Repeat("p", parents).ToList()
};
FolderProgress P(params CommitNode[] versions) => FolderProgress.From(versions, now);
CommitNode[] Same(int n, int daysAgo = 0) => Enumerable.Range(0, n).Select(_ => V(daysAgo)).ToArray();
bool Has(FolderProgress p, string badge) => p.Badges.Single(b => b.Name == badge).IsEarned;

MainDashboardViewModel NewVm(IRepositoryManager repo, IAppSettingsStore store) =>
    new(repo, new IntelligentStorageEngine(@"C:\nope.zip"), new MockNetworkNodeCoordinator(), new SpecializedFileHandler(),
        new InMemoryRecentRepositoryStore(), false, store);

string temp = Path.Combine(Path.GetTempPath(), "ventrail-progress-" + Guid.NewGuid().ToString("N")[..6]);
Directory.CreateDirectory(temp);
try
{
    Console.WriteLine("--- levels ---");
    var empty = P();
    Check("no versions: level 1, nothing earned", empty.Level == 0 && empty.LevelPercent == 0 && empty.Badges.All(b => !b.IsEarned));
    Check("1 version: level 2", P(Same(1)).LevelTitle == "Level 2: Note taker", P(Same(1)).LevelTitle);
    Check("4 versions: not yet Keeper; 5: Keeper", P(Same(4)).LevelName == "Note taker" && P(Same(5)).LevelName == "Keeper");
    Check("the bar shows the way to the next level", P(Same(10)).LevelPercent == 50 && P(Same(10)).LevelText.Contains("5 more to reach Organiser"), P(Same(10)).LevelText);
    Check("top level: full bar, no 'more to reach'", P(Same(250)).LevelPercent == 100 && !P(Same(250)).LevelText.Contains("more"));
    Check("merges made by Git don't count", P(V(0), V(0, parents: 2)).Versions == 1);

    Console.WriteLine("--- streak and week ---");
    Check("today, yesterday, the day before: 3", P(V(0), V(1), V(2)).StreakDays == 3);
    Check("several versions on one day count once", P(V(0), V(0), V(1)).StreakDays == 2);
    Check("nothing yet today: yesterday's streak still stands", P(V(1), V(2)) is { StreakDays: 2, SavedToday: false });
    Check("a missed day ends it", P(V(2), V(3)).StreakDays == 0);
    Check("the order of versions doesn't matter", P(V(2), V(0), V(1)).StreakDays == 3);
    Check("a version dated in the future is ignored for days", P(V(-2), V(0)).StreakDays == 1 && P(V(-2), V(0)).Week.Count(d => d.IsSaved) == 1);
    var week = P(V(0), V(2), V(3)).Week;
    Check("the week runs Monday to Sunday", string.Concat(week.Select(d => d.Letter)) == "MTWTFSS");
    Check("  ...Monday and today filled in, last Sunday isn't", week.Select(d => d.IsSaved).SequenceEqual(new[] { true, false, true, false, false, false, false }));
    Check("  ...today is marked", week.Single(d => d.IsToday).Tip.StartsWith("Wednesday"));
    var sunday = FolderProgress.From(new[] { V(0) }, new DateTime(2026, 12, 27, 9, 0, 0));
    Check("on a Sunday it is still the same week", sunday.Week[6].IsToday && sunday.Week[2].IsSaved);

    Console.WriteLine("--- badges ---");
    Check("First step", Has(P(V(0)), "First step"));
    Check("Steady week: 3 days in one week", Has(P(V(0), V(1), V(2)), "Steady week"));
    Check("  ...not 3 days over two weeks", !Has(P(V(1), V(2), V(3)), "Steady week"));
    Check("Storyteller: 5 descriptions", Has(P(Enumerable.Range(0, 5).Select(_ => V(0, "why")).ToArray()), "Storyteller") && !Has(P(Same(5)), "Storyteller"));
    Check("On a roll: 7 days, kept after the streak ends",
          Has(P(Enumerable.Range(10, 7).Select(d => V(d)).ToArray()), "On a roll") && !Has(P(Enumerable.Range(0, 6).Select(d => V(d)).ToArray()), "On a roll"));
    Check("Safe hands: 25 versions", Has(P(Same(25)), "Safe hands") && !Has(P(Same(24)), "Safe hands"));
    Check("Old friend: 30 days", Has(P(V(0), V(30)), "Old friend") && !Has(P(V(0), V(29)), "Old friend"));
    Check("every badge says how to earn it", empty.Badges.All(b => b.Tip.StartsWith("Not yet: ") && b.HowTo.Length > 10));

    Console.WriteLine("--- cheers ---");
    Check("an ordinary save stays quiet", FolderProgress.CelebrationFor(P(Same(6)), P(Same(7))) is null);
    var level = FolderProgress.CelebrationFor(P(Same(4)), P(Same(5)));
    Check("a new level", level?.Title == "Level 3: Keeper!", level?.Title ?? "none");
    var badge = FolderProgress.CelebrationFor(P(Same(24)), P(Same(25)));
    Check("a new badge", badge?.Title == "New badge: Safe hands", badge?.Title ?? "none");
    var both = FolderProgress.CelebrationFor(P(), P(V(0)));
    Check("a badge and a level together: one message", both!.Title.Contains("First step") && both.Text.Contains("Note taker"), both.Text);
    // Tuesday to Thursday of last week already earned Steady week, so only the streak is new.
    var old = new[] { V(6), V(7), V(8) };
    var streak = FolderProgress.CelebrationFor(P(old.Concat(new[] { V(1), V(2) }).ToArray()), P(old.Concat(new[] { V(0), V(1), V(2) }).ToArray()));
    Check("3 days in a row", streak?.Title == "3 days in a row!", streak?.Title ?? "none");

    Console.WriteLine("--- in the app, with a real folder ---");
    string root = Path.Combine(temp, "Thesis");
    Directory.CreateDirectory(root);
    var store = new InMemoryAppSettingsStore(new AppSettings { HasSeenTour = true });
    var vm = NewVm(new RepositoryManager(), store);
    Check("no folder open: no card", !vm.IsProgressVisible);
    await vm.InitializeDashboardAsync(root);
    Check("folder open: the card shows", vm.IsProgressVisible && vm.ProgressMessage.Contains("first version"), vm.ProgressMessage);

    async Task Save(int n)
    {
        File.WriteAllText(Path.Combine(root, "notes.txt"), $"draft {n}\n");
        await vm.RefreshCommand.ExecuteAsync(null);
        await vm.StageAllCommand.ExecuteAsync(null);
        vm.DismissTipCommand.Execute(null);
        vm.CommitMessage = $"Draft {n}";
        await vm.CommitCommand.ExecuteAsync(null);
    }
    await Save(1);
    Check("first save: the usual tip, not two at once", vm.CurrentTip?.Id == "first-save", vm.CurrentTip?.Id ?? "none");
    Check("  ...and the card counts it", vm.Progress is { Versions: 1, SavedToday: true, StreakDays: 1 } && vm.ProgressMessage.Contains("saved today"), vm.ProgressMessage);
    await Save(2);
    Check("second save: quiet", vm.CurrentTip is null, vm.CurrentTip?.Title ?? "none");
    await Save(3);
    await Save(4);
    await Save(5);
    Check("fifth save: the guide cheers", vm.IsTipVisible && vm.CurrentTip?.Title == "Level 3: Keeper!", vm.CurrentTip?.Title ?? "none");
    vm.DoTipActionCommand.Execute(null);
    Check("  ...'See progress' opens Home", vm.CurrentPage == AppPage.Welcome && !vm.IsTipVisible);

    File.WriteAllText(Path.Combine(root, "notes.txt"), "newer\n");
    await vm.RefreshCommand.ExecuteAsync(null);
    Check("new changes after saving today are mentioned", vm.ProgressMessage.Contains("1 newer change can"), vm.ProgressMessage);

    Console.WriteLine("--- setting ---");
    vm.ShowProgress = false;
    Check("off: card gone, and remembered", !vm.IsProgressVisible && !store.Load().ShowProgress && !NewVm(new RepositoryManager(), store).ShowProgress);
    for (int i = 6; i <= 15; i++)
    {
        await Save(i);
    }
    Check("off: no cheer, even for a new level", vm.Progress.LevelName == "Organiser" && vm.CurrentTip is null, vm.CurrentTip?.Title ?? "none");
    vm.ShowProgress = true;
    Check("on again: nothing was lost", vm.IsProgressVisible && vm.Progress.Versions == 15);

    Console.WriteLine("--- demo ---");
    var demo = NewVm(new MockRepositoryManager(), new InMemoryAppSettingsStore(new AppSettings { HasSeenTour = true }));
    await demo.InitializeDashboardAsync(@"C:\Demo\Thesis");
    Check("demo folder has progress to show", demo.IsProgressVisible && demo.Progress.Versions == 3);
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

using System.IO;
using System.IO.Compression;
using System.Security;
using System.Text;
using Ventrail.Models;
using Ventrail.Services.Contracts;
using Ventrail.Services.Implementations;
using Ventrail.Services.Mock;
using Ventrail.ViewModels;

// Context-aware features: the "What next?" card on Home, the unsaved count and window title,
// temporary-file spotting (.gitignore), the guide's one-time tips, one file's history,
// saving unsaved edits before a restore, picture and Word comparisons, and the right-click menus.
// Uses real repositories in a temp folder.

int pass = 0, fail = 0;
void Check(string name, bool ok, string detail = "")
{
    if (ok) pass++; else fail++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name} {detail}");
}
async Task WaitFor(Func<bool> cond)
{
    for (int i = 0; i < 100 && !cond(); i++)
    {
        await Task.Delay(50);
    }
}

MainDashboardViewModel NewVm(IRepositoryManager repo, IAppSettingsStore? store = null, IRecentRepositoryStore? recent = null) =>
    new(repo, new IntelligentStorageEngine(@"C:\nope.zip"), new MockNetworkNodeCoordinator(), new SpecializedFileHandler(),
        recent ?? new InMemoryRecentRepositoryStore(), false,
        store ?? new InMemoryAppSettingsStore(new AppSettings { HasSeenTour = true }));

// A minimal Word document: one w:p per string (or the raw XML of a paragraph if it starts with "<").
byte[] Docx(params string[] paragraphs)
{
    using var ms = new MemoryStream();
    using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
    {
        using var w = new StreamWriter(zip.CreateEntry("word/document.xml").Open(), new UTF8Encoding(false));
        w.Write("<?xml version=\"1.0\" encoding=\"UTF-8\"?><w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>");
        foreach (string p in paragraphs)
        {
            w.Write(p.StartsWith("<") ? p : $"<w:p><w:r><w:t xml:space=\"preserve\">{SecurityElement.Escape(p)}</w:t></w:r></w:p>");
        }
        w.Write("</w:body></w:document>");
    }
    return ms.ToArray();
}

string temp = Path.Combine(Path.GetTempPath(), "ventrail-context-" + Guid.NewGuid().ToString("N")[..6]);
Directory.CreateDirectory(temp);
try
{
    // ===================== Temporary files =====================
    Console.WriteLine("--- temporary files ---");
    Check("Word lock file", JunkFileDetector.PatternFor("~$apter3.docx") == "~$*");
    Check("  ...in a sub-folder too", JunkFileDetector.PatternFor("chapters/~$intro.docx") == "~$*");
    Check("Thumbs.db (any case)", JunkFileDetector.PatternFor("figures/thumbs.DB") == "Thumbs.db");
    Check(".DS_Store", JunkFileDetector.PatternFor(".DS_Store") == ".DS_Store");
    Check("anything in __pycache__", JunkFileDetector.PatternFor("src/__pycache__/model.cpython-311.pyc") == "__pycache__/");
    Check("Jupyter checkpoints", JunkFileDetector.PatternFor("analysis/.ipynb_checkpoints/a-checkpoint.ipynb") == ".ipynb_checkpoints/");
    Check("LibreOffice lock file", JunkFileDetector.PatternFor(".~lock.report.odt#") == ".~lock.*#");
    Check("real files are not junk", !JunkFileDetector.IsJunk("report.docx") && !JunkFileDetector.IsJunk("notes/todo.md")
                                     && !JunkFileDetector.IsJunk("data/thumbs.csv") && !JunkFileDetector.IsJunk("pycache_notes.txt"));
    Check("every pattern says who makes the files", JunkFileDetector.Describe("Thumbs.db").Contains("Windows")
                                                    && JunkFileDetector.Describe("~$*").Contains("Word"));
    string gi = JunkFileDetector.AddToGitignore("bin/\n", new[] { "~$*", "Thumbs.db", "~$*" });
    Check(".gitignore: keeps what was there, adds each pattern once",
          gi.StartsWith("bin/\n") && gi.Split('\n').Count(l => l.Trim() == "~$*") == 1 && gi.Contains("Thumbs.db"), gi.Replace("\n", "|"));
    Check("  ...and adding them again changes nothing", JunkFileDetector.AddToGitignore(gi, new[] { "Thumbs.db" }) == gi);

    // ===================== Word documents =====================
    Console.WriteLine("--- Word documents ---");
    var paras = WordDocumentDiff.ReadParagraphs(Docx("Intro", "<w:p><w:r><w:t>Hel</w:t><w:t>lo</w:t></w:r><w:r><w:tab/><w:t>there</w:t></w:r></w:p>", "<w:p/>"));
    Check("reads paragraphs, joining split text runs", paras is { Count: 3 } && paras[1] == "Hello\tthere" && paras[2] == "",
          paras is null ? "null" : string.Join("|", paras));
    Check("not a Word document -> null", WordDocumentDiff.ReadParagraphs(Encoding.UTF8.GetBytes("plain text")) is null);

    var many = Enumerable.Range(1, 20).Select(i => $"Paragraph {i}.").ToArray();
    var edited = many.ToArray();
    edited[9] = "Paragraph 10, rewritten.";
    var wd = WordDocumentDiff.Build("thesis.docx", Docx(many), Docx(edited))!;
    Check("a changed paragraph: removed + added", wd.LinesRemoved == 1 && wd.LinesAdded == 1
          && wd.Lines.Any(l => l.Kind == DiffLineKind.Added && l.Text == "Paragraph 10, rewritten."));
    Check("  ...with one paragraph around it, not the whole document", wd.Lines.Count(l => l.Kind == DiffLineKind.Context) == 2,
          $"{wd.Lines.Count} rows");
    Check("  ...and says it's paragraphs", wd.Summary.Contains("1 paragraph(s) added") && wd.Summary.Contains("Word document"), wd.Summary);
    var bold = WordDocumentDiff.Build("a.docx", Docx("Same words"), Docx("<w:p><w:r><w:rPr><w:b/></w:rPr><w:t>Same words</w:t></w:r></w:p>"))!;
    Check("only formatting changed -> says so", !bold.CanShowLines && bold.Message!.Contains("Only formatting"), bold.Message ?? "");
    var added = WordDocumentDiff.Build("new.docx", null, Docx("First line", "Second line"))!;
    Check("new document: every paragraph added", added.LinesAdded == 2 && added.LinesRemoved == 0);

    // ===================== Real repository: pictures, Word, ignoring =====================
    Console.WriteLine("--- comparisons in a real folder ---");
    string root = Path.Combine(temp, "Thesis");
    Directory.CreateDirectory(root);
    var rm = new RepositoryManager();
    rm.InitRepository(root);
    // New folders get Ventrail's starter .gitignore (which already skips Thumbs.db, ~$ files ...).
    // Remove it so this folder is like one tracked before Ventrail, where the spotting matters.
    File.Delete(Path.Combine(root, ".gitignore"));
    byte[] pic1 = { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 }, pic2 = { 0x89, 0x50, 0x4E, 0x47, 9, 9, 9, 9 };
    File.WriteAllBytes(Path.Combine(root, "chart.png"), pic1);
    File.WriteAllBytes(Path.Combine(root, "chapter.docx"), Docx("Method", "We asked 80 students.", "Results"));
    File.WriteAllText(Path.Combine(root, "notes.txt"), "v1\n");
    rm.StageAll();
    rm.Commit("First draft", "Tester");
    string firstHash = rm.GetCommitHistory()[0].Hash;

    File.WriteAllBytes(Path.Combine(root, "chart.png"), pic2);
    File.WriteAllBytes(Path.Combine(root, "chapter.docx"), Docx("Method", "We asked 120 students.", "Results"));
    var picDiff = rm.GetFileDiff("chart.png");
    Check("changed picture: both copies, side by side", picDiff.IsPicture && picDiff.OldImage!.SequenceEqual(pic1)
          && picDiff.NewImage!.SequenceEqual(pic2) && !picDiff.ShowsMessageOnly);
    var addedPic = rm.GetFileDiffInCommit("chart.png", firstHash);
    Check("History: a picture added in a version has no 'before'", addedPic.IsPicture && !addedPic.HasOldImage && addedPic.HasNewImage);
    var docDiff = rm.GetFileDiff("chapter.docx");
    Check("changed Word document: compared paragraph by paragraph",
          docDiff.Unit == "paragraph" && docDiff.Lines.Any(l => l.Kind == DiffLineKind.Added && l.Text == "We asked 120 students.")
          && docDiff.Lines.Any(l => l.Kind == DiffLineKind.Removed && l.Text == "We asked 80 students."), docDiff.Summary);
    rm.StageAll();
    rm.Commit("More students", "Tester");
    string secondHash = rm.GetCommitHistory()[0].Hash;
    var docInVersion = rm.GetFileDiffInCommit("chapter.docx", secondHash);
    Check("History: what a version changed in a Word document", docInVersion.LinesAdded == 1 && docInVersion.LinesRemoved == 1,
          docInVersion.Summary);

    File.WriteAllText(Path.Combine(root, "~$apter.docx"), "lock");
    File.WriteAllText(Path.Combine(root, "Thumbs.db"), "previews");
    Check("temporary files show up as new files", rm.ScanWorkingDirectory().Count(f => JunkFileDetector.IsJunk(f.FilePath)) == 2);
    Check("ignoring writes .gitignore", rm.IgnorePatterns(new[] { "~$*", "Thumbs.db" }) && File.Exists(Path.Combine(root, ".gitignore")));
    var afterIgnore = rm.ScanWorkingDirectory();
    Check("  ...they stop showing; .gitignore is the only new file",
          afterIgnore.Count == 1 && afterIgnore[0].FilePath == ".gitignore", string.Join(",", afterIgnore.Select(f => f.FilePath)));
    Check("  ...the files themselves are still there", File.Exists(Path.Combine(root, "Thumbs.db")));
    Check("  ...and ignoring again changes nothing", !rm.IgnorePatterns(new[] { "Thumbs.db" }));
    rm.StageAll();
    rm.Commit("Ignore temporary files", "Tester");

    // ===================== The view model in that folder =====================
    Console.WriteLine("--- Home: what next? ---");
    var recentFile = Path.Combine(temp, "recent.json");
    var none = NewVm(new MockRepositoryManager(), recent: new JsonRecentRepositoryStore(recentFile));
    Check("nothing open, nothing recent -> open a folder", none.NextStep.Kind == NextStepKind.OpenFolder);
    var recent = new JsonRecentRepositoryStore(recentFile);
    recent.Add(root);
    var back = NewVm(new MockRepositoryManager(), recent: new JsonRecentRepositoryStore(recentFile));
    Check("nothing open, folder used before -> open it again",
          back.NextStep.Kind == NextStepKind.ReopenRecent && back.NextStep.ActionText == "Open Thesis", back.NextStep.ActionText);

    var store = new InMemoryAppSettingsStore(new AppSettings { HasSeenTour = true });
    var vm = NewVm(rm, store);
    await vm.InitializeDashboardAsync(root);
    Check("all saved -> says so, with the last version", vm.NextStep.Kind == NextStepKind.AllSaved && vm.NextStep.IsGoodNews
          && vm.NextStep.Text.Contains("Ignore temporary files"), vm.NextStep.Text);
    Check("window title: just the folder", vm.WindowTitle == "Thesis - Ventrail", vm.WindowTitle);

    File.WriteAllText(Path.Combine(root, "notes.txt"), "v2\n");
    File.WriteAllText(Path.Combine(root, "plan.txt"), "new\n");
    File.Delete(Path.Combine(root, "chart.png"));
    await vm.RefreshCommand.ExecuteAsync(null);
    var step = vm.NextStep;
    Check("changes -> save them, in plain words", step.Kind == NextStepKind.SaveChanges
          && step.Text.Contains("changed 1 file, added 1 and deleted 1") && step.Text.Contains("since your last version"), step.Text);
    Check("  ...the button opens Changes", ((Func<bool>)(() => { vm.CurrentPage = AppPage.Welcome; vm.DoNextStepCommand.Execute(null); return vm.CurrentPage == AppPage.Staging; }))());
    Check("window title counts the unsaved files", vm.WindowTitle == "Thesis (3 unsaved) - Ventrail", vm.WindowTitle);
    Check("red count's tooltip explains it", vm.UnsavedBadgeTip.StartsWith("3 files changed since your last saved version"), vm.UnsavedBadgeTip);

    string emptyRoot = Path.Combine(temp, "Empty");
    Directory.CreateDirectory(emptyRoot);
    var emptyVm = NewVm(new RepositoryManager());
    await emptyVm.InitializeDashboardAsync(emptyRoot);
    Check("empty new folder -> add your files", emptyVm.NextStep.Kind == NextStepKind.AddFiles, emptyVm.NextStep.Kind.ToString());
    File.WriteAllText(Path.Combine(emptyRoot, "a.txt"), "hi\n");
    await emptyVm.RefreshCommand.ExecuteAsync(null);
    Check("files but no version yet -> save your first version", emptyVm.NextStep.Kind == NextStepKind.FirstSave);

    // ---------- temporary files in the view model ----------
    Console.WriteLine("--- temporary files in the app ---");
    File.WriteAllText(Path.Combine(root, "figures-desktop.ini"), "x");   // not junk (name differs)
    File.WriteAllText(Path.Combine(root, "desktop.ini"), "x");
    File.WriteAllText(Path.Combine(root, "draft.tmp"), "x");
    await vm.RefreshCommand.ExecuteAsync(null);
    Check("spotted, with names", vm.HasJunkFiles && vm.JunkFiles.Count == 2 && vm.JunkSummary.Contains("desktop.ini"), vm.JunkSummary);
    Check("  ...and a tip about them on Changes", vm.CurrentTip?.Id == "first-junk", vm.CurrentTip?.Id ?? "none");
    vm.SelectedFile = vm.Changes.First(f => f.FilePath == "draft.tmp");
    Check("right-click knows it's a temporary file", vm.SelectedFileIsJunk);
    vm.SelectedFile = vm.Changes.First(f => f.FilePath == "plan.txt");
    Check("  ...and that a real file isn't", !vm.SelectedFileIsJunk);
    vm.DismissJunkCommand.Execute(null);
    Check("Not now hides the note", !vm.HasJunkFiles && vm.JunkFiles.Count == 2);
    vm.Changes.First(f => f.FilePath == "draft.tmp").IsStaged = true;
    rm.Stage("draft.tmp");
    await vm.IgnoreJunkCommand.ExecuteAsync(null);
    Check("Ignore them: gone from Changes, even a ticked one", vm.JunkFiles.Count == 0 && vm.Changes.All(f => f.FilePath != "draft.tmp"));
    Check("  ...and the real files stay", vm.Changes.Any(f => f.FilePath == "figures-desktop.ini") && File.Exists(Path.Combine(root, "draft.tmp")));

    // ---------- tips ----------
    Console.WriteLine("--- the guide's tips ---");
    vm.DismissTipCommand.Execute(null);
    Check("Got it closes the tip", !vm.IsTipVisible);
    Check("tips are saved as seen", store.Load().SeenTips.Contains("first-junk"));
    foreach (var f in vm.Changes) f.IsStaged = true;
    vm.StageAllCommand.Execute(null);
    await WaitFor(() => !vm.IsBusy);
    vm.CommitMessage = "Notes and plan";
    await vm.CommitCommand.ExecuteAsync(null);
    Check("after a save: 'Your first version is saved!'", vm.CurrentTip?.Id == "first-save" && vm.CurrentTip.HasAction, vm.CurrentTip?.Id ?? "none");
    vm.DoTipActionCommand.Execute(null);
    Check("  ...its button opens History", vm.CurrentPage == AppPage.History);
    Check("first visit to History: the timeline tip", vm.CurrentTip?.Id == "first-history", vm.CurrentTip?.Id ?? "none");
    vm.CurrentPage = AppPage.Welcome;
    Check("  ...the tip leaves with the page", !vm.IsTipVisible);
    vm.CurrentPage = AppPage.History;
    Check("each tip only once", !vm.IsTipVisible);
    Check("a tip never covers the tour", ((Func<bool>)(() => { vm.StartTourCommand.Execute(null); bool shown = vm.ShowTip("first-files"); vm.EndTourCommand.Execute(null); return !shown && !vm.IsTipVisible; }))());
    vm.ShowGuideTips = false;
    vm.CurrentPage = AppPage.Files;
    Check("tips off: none shown", !vm.IsTipVisible && !store.Load().ShowGuideTips);
    vm.ResetTipsCommand.Execute(null);
    Check("Show the tips again: on, and forgotten", vm.ShowGuideTips && store.Load().SeenTips.Count == 0);
    Check("a new session remembers which tips were seen",
          ((Func<bool>)(() => { vm.ShowTip("first-network"); return NewVm(rm, store).ShowTip("first-network") == false; }))());
    Check("every tip has a pose picture", MainDashboardViewModel.AllTips.All(t => t.Pose.Length > 0 && t.Text.Length > 30));

    // ---------- one file's history ----------
    Console.WriteLine("--- one file's history ---");
    Check("History shows every version", vm.HistoryView.Count == vm.History.Count && vm.History.Count == 4, $"{vm.History.Count}");
    await vm.ShowFileHistoryCommand.ExecuteAsync("chapter.docx");
    Check("See this file's history: only the versions that changed it",
          vm.HasHistoryFilter && vm.HistoryView.Count == 2 && vm.CurrentPage == AppPage.History, $"{vm.HistoryView.Count}");
    Check("  ...with that file picked in the newest one", vm.SelectedCommit == vm.HistoryView[0] && vm.SelectedCommitFile?.FilePath == "chapter.docx");
    Check("  ...and its name on the bar", vm.HistoryFilterName == "chapter.docx");
    vm.ClearHistoryFilterCommand.Execute(null);
    Check("Show all: every version again", !vm.HasHistoryFilter && vm.HistoryView.Count == vm.History.Count);
    await vm.ShowFileHistoryCommand.ExecuteAsync("never-saved.txt");
    Check("a file no version changed: says so, timeline unchanged", !vm.HasHistoryFilter && vm.ToastMessage.Contains("No saved version"));

    // ---------- restore: save unsaved edits first ----------
    Console.WriteLine("--- restore with unsaved edits ---");
    string notes = Path.Combine(root, "notes.txt");
    File.WriteAllText(notes, "v3 unsaved\n");
    File.WriteAllText(Path.Combine(root, "other.txt"), "ticked\n");
    await vm.RefreshCommand.ExecuteAsync(null);
    vm.Changes.First(f => f.FilePath == "other.txt").IsStaged = true;
    await vm.ToggleStageCommand.ExecuteAsync(vm.Changes.First(f => f.FilePath == "other.txt"));
    int versions = vm.History.Count;
    vm.SelectedCommit = vm.History.First(c => c.Hash == firstHash);
    vm.SelectedCommitFile = vm.CommitFiles.First(f => f.FilePath == "notes.txt");
    var restore = vm.RestoreSelectedFileCommand.ExecuteAsync(null);
    await WaitFor(() => vm.IsDialogOpen);
    Check("unsaved edits -> asks to save them first, with three choices",
          vm.IsDialogOpen && vm.HasDialogAlt && vm.DialogConfirmText.StartsWith("Save first") && vm.DialogMessage.Contains("haven't saved"),
          vm.DialogTitle);
    vm.ConfirmDialogCommand.Execute(null);
    await restore;
    Check("Save first: the edits became a version", vm.History.Count == versions + 1 && vm.History[0].Message.StartsWith("Before restoring notes.txt"),
          vm.History[0].Message);
    Check("  ...holding only that file", rm.GetFilesInCommit(vm.History[0].Hash).Select(f => f.FilePath).SequenceEqual(new[] { "notes.txt" }));
    Check("  ...then the old copy came back", File.ReadAllText(notes) == "v1\n");
    Check("  ...and the other ticked file is still ticked", vm.Changes.FirstOrDefault(f => f.FilePath == "other.txt")?.IsStaged == true);
    Check("  ...and the restore tip shows", vm.CurrentTip?.Id == "first-restore", vm.CurrentTip?.Id ?? "none");

    File.WriteAllText(notes, "v4 unsaved\n");
    await vm.RefreshCommand.ExecuteAsync(null);
    versions = vm.History.Count;
    vm.SelectedCommit = vm.History.First(c => c.Hash == firstHash);
    vm.SelectedCommitFile = vm.CommitFiles.First(f => f.FilePath == "notes.txt");
    restore = vm.RestoreSelectedFileCommand.ExecuteAsync(null);
    await WaitFor(() => vm.IsDialogOpen);
    vm.ChooseDialogAlternativeCommand.Execute(null);
    await restore;
    Check("Restore without saving: no new version, old copy back", vm.History.Count == versions && File.ReadAllText(notes) == "v1\n");

    File.WriteAllText(notes, "v5 unsaved\n");
    await vm.RefreshCommand.ExecuteAsync(null);
    vm.SelectedCommit = vm.History.First(c => c.Hash == firstHash);
    vm.SelectedCommitFile = vm.CommitFiles.First(f => f.FilePath == "notes.txt");
    restore = vm.RestoreSelectedFileCommand.ExecuteAsync(null);
    await WaitFor(() => vm.IsDialogOpen);
    vm.CancelDialogCommand.Execute(null);
    await restore;
    Check("Cancel: the edits stay", File.ReadAllText(notes) == "v5 unsaved\n" && vm.History.Count == versions);

    vm.SelectedCommit = vm.History.First(c => c.Hash == firstHash);
    vm.SelectedCommitFile = vm.CommitFiles.First(f => f.FilePath == "chapter.docx");
    restore = vm.RestoreSelectedFileCommand.ExecuteAsync(null);
    await WaitFor(() => vm.IsDialogOpen);
    Check("no unsaved edits -> the usual two-button question", vm.IsDialogOpen && !vm.HasDialogAlt && vm.DialogTitle == "Restore this file?");
    vm.CancelDialogCommand.Execute(null);
    await restore;

    // ---------- right-click menus ----------
    Console.WriteLine("--- right-click menus ---");
    vm.CurrentPage = AppPage.Staging;
    var notesChange = vm.Changes.First(f => f.FilePath == "notes.txt");
    vm.SelectedFile = notesChange;
    bool wasTicked = notesChange.IsStaged;
    Check("menu offers the right tick action", vm.SelectedFileTickText.StartsWith(wasTicked ? "Untick" : "Tick"), vm.SelectedFileTickText);
    await vm.ToggleSelectedStageCommand.ExecuteAsync(null);
    Check("  ...and it flips the tick", vm.Changes.First(f => f.FilePath == "notes.txt").IsStaged != wasTicked);
    Check("'See this file's history' only when there is history to show",
          vm.ShowFileHistoryCommand.CanExecute("notes.txt") && !vm.ShowFileHistoryCommand.CanExecute("")
          && !NewVm(new RepositoryManager()).ShowFileHistoryCommand.CanExecute("notes.txt"));

    // ===================== Demo data =====================
    Console.WriteLine("--- demo ---");
    var demo = NewVm(new MockRepositoryManager());
    await demo.InitializeDashboardAsync(@"C:\Demo\Thesis");
    Check("demo has temporary files to tidy", demo.HasJunkFiles && demo.JunkFiles.Count == 2);
    await demo.IgnoreJunkCommand.ExecuteAsync(null);
    Check("  ...and ignoring them works", !demo.HasJunkFiles && demo.Changes.Any(f => f.FilePath == ".gitignore"));
    demo.SelectedFile = demo.Changes.First(f => f.FilePath == "Chapter3_Methodology.docx");
    await WaitFor(() => demo.InlineDiff?.FilePath == "Chapter3_Methodology.docx");
    Check("demo Word document compares by paragraph", demo.InlineDiff?.Unit == "paragraph" && demo.InlineDiff.CanShowLines);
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

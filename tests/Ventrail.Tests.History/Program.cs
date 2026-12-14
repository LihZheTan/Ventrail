using System.IO;
using Ventrail.Models;
using Ventrail.Services.Contracts;
using Ventrail.Services.Implementations;
using Ventrail.Services.Mock;
using Ventrail.ViewModels;

// History page: what a saved version changed in a file, line by line (that version against the one before).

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

string root = Path.Combine(Path.GetTempPath(), "ventrail-hist-" + Guid.NewGuid().ToString("N")[..6]);
Directory.CreateDirectory(root);
void Write(string rel, string text) => File.WriteAllText(Path.Combine(root, rel), text);

var rm = new RepositoryManager();
rm.InitRepository(root);
string Save(string message)
{
    rm.StageAll();
    rm.Commit(message, "Tester");
    return rm.GetCommitHistory()[0].Hash;
}

const string Notebook1 = """{"cells":[{"cell_type":"code","source":["print(1)\n"],"metadata":{},"outputs":[],"execution_count":null}],"metadata":{},"nbformat":4,"nbformat_minor":5}""";
const string Notebook2 = """{"cells":[{"cell_type":"code","source":["print(2)\n"],"metadata":{},"outputs":[],"execution_count":null}],"metadata":{},"nbformat":4,"nbformat_minor":5}""";

try
{
    // ---------- version 1: new files ----------
    Write("notes.txt", "alpha\nbeta\ngamma\n");
    Write("old.txt", "keep me\nfor now\n");
    Write("empty.txt", "");
    File.WriteAllBytes(Path.Combine(root, "photo.bin"), new byte[] { 0, 1, 2, 0, 255, 0, 9 });
    Write("analysis.ipynb", Notebook1);
    Write("same.txt", "never changes\n");
    string v1 = Save("First draft");

    Console.WriteLine("--- a new file ---");
    var d = rm.GetFileDiffInCommit("notes.txt", v1);
    Check("every line shown as added", d.LinesAdded == 3 && d.LinesRemoved == 0 && d.Lines.All(l => l.Kind == DiffLineKind.Added), d.Summary);
    Check("  ...numbered 1, 2, 3", d.Lines.Select(l => l.NewLineNumber).SequenceEqual(new int?[] { 1, 2, 3 }));
    Check("  ...with the text", d.Lines[1].Text == "beta");
    Check("empty new file: says so", rm.GetFileDiffInCommit("empty.txt", v1).Message == "This file was added empty.",
          rm.GetFileDiffInCommit("empty.txt", v1).Summary);
    var bin = rm.GetFileDiffInCommit("photo.bin", v1);
    Check("binary file: friendly message, no lines", !bin.CanShowLines && bin.Message!.Contains("can't be compared"), bin.Summary);

    // ---------- version 2: edits, a deletion, a rename ----------
    Write("notes.txt", "alpha\nBETA\ngamma\ndelta\n");
    File.Delete(Path.Combine(root, "old.txt"));
    Write("analysis.ipynb", Notebook2);
    File.Move(Path.Combine(root, "empty.txt"), Path.Combine(root, "blank.txt"));
    string v2 = Save("Second draft");

    Console.WriteLine("--- an edited file ---");
    d = rm.GetFileDiffInCommit("notes.txt", v2);
    Check("1 line removed, 2 added", d.LinesRemoved == 1 && d.LinesAdded == 2, d.Summary);
    Check("  ...the old and new line", d.Lines.Any(l => l.Kind == DiffLineKind.Removed && l.Text == "beta" && l.OldLineNumber == 2)
                                     && d.Lines.Any(l => l.Kind == DiffLineKind.Added && l.Text == "BETA" && l.NewLineNumber == 2));
    Check("  ...unchanged lines around them as context", d.Lines.Any(l => l.Kind == DiffLineKind.Context && l.Text == "alpha"));
    Check("  ...a hunk header", d.Lines.FirstOrDefault()?.Kind == DiffLineKind.Hunk, d.Lines.FirstOrDefault()?.Text ?? "");

    var gone = rm.GetFileDiffInCommit("old.txt", v2);
    Check("deleted in this version: every line removed", gone.LinesRemoved == 2 && gone.LinesAdded == 0
          && gone.Lines.Select(l => l.OldLineNumber).SequenceEqual(new int?[] { 1, 2 }), gone.Summary);

    var nb = rm.GetFileDiffInCommit("analysis.ipynb", v2);
    Check("notebook: compared cell by cell", nb.Note?.StartsWith("Notebook") == true && nb.LinesAdded == 1 && nb.LinesRemoved == 1, nb.Summary);

    var renamed = rm.GetFilesInCommit(v2).FirstOrDefault(f => f.FilePath == "blank.txt");
    var rd = rm.GetFileDiffInCommit("blank.txt", v2);
    Check("renamed file: no crash, explained", renamed != null && (renamed.TrackStatus == "Renamed"
          ? rd.Message == "Renamed from empty.txt, with no text changes."
          : rd.Message == "This file was added empty."), $"{renamed?.TrackStatus}: {rd.Summary}");

    Console.WriteLine("--- each version keeps its own changes ---");
    Write("notes.txt", "unsaved work\n");   // not saved: must not show up in History
    d = rm.GetFileDiffInCommit("notes.txt", v1);
    Check("older version still shows its own change (3 added)", d.LinesAdded == 3 && d.LinesRemoved == 0, d.Summary);
    d = rm.GetFileDiffInCommit("notes.txt", v2);
    Check("unsaved edits don't leak into History", d.LinesAdded == 2 && !d.Lines.Any(l => l.Text == "unsaved work"), d.Summary);
    Check("file this version didn't touch: says so", rm.GetFileDiffInCommit("same.txt", v2).Message == "This version did not change this file.");
    Check("file not in the version: says so", rm.GetFileDiffInCommit("nothing.txt", v2).Message == "\"nothing.txt\" is not part of this version.");
    string err;
    try
    {
        rm.GetFileDiffInCommit("notes.txt", "0000000000000000000000000000000000000000");
        err = "<no exception>";
    }
    catch (VentrailException ex)
    {
        err = ex.Message;
    }
    Check("unknown version: friendly error", err.Contains("was not found"), err);

    // ---------- the History page (real repository) ----------
    Console.WriteLine("--- History page ---");
    MainDashboardViewModel NewVm(IRepositoryManager repo) => new(repo,
        new IntelligentStorageEngine(@"C:\nope.zip"), new MockNetworkNodeCoordinator(), new SpecializedFileHandler(),
        new InMemoryRecentRepositoryStore(), true);

    var vm = NewVm(rm);
    await vm.InitializeDashboardAsync(root);
    vm.SelectedCommit = vm.History.First(c => c.Hash == v2);
    await WaitFor(() => !vm.IsCommitDiffLoading && vm.CommitDiff != null);
    Check("picking a version selects its first file", vm.SelectedCommitFile?.FilePath == vm.CommitFiles.First().FilePath && vm.HasSelectedCommitFile,
          vm.SelectedCommitFile?.FilePath ?? "none");
    Check("  ...and shows its changes straight away", vm.CommitDiff?.FilePath == vm.SelectedCommitFile?.FilePath, vm.CommitDiff?.Summary ?? "");

    vm.SelectedCommitFile = vm.CommitFiles.First(f => f.FilePath == "notes.txt");
    await WaitFor(() => !vm.IsCommitDiffLoading && vm.CommitDiff?.FilePath == "notes.txt");
    Check("picking a file shows its lines", vm.HasCommitDiffLines && vm.CommitDiff!.LinesAdded == 2 && vm.CommitDiff.LinesRemoved == 1,
          vm.CommitDiff?.Summary ?? "");
    Check("restore is available for the picked file", vm.RestoreSelectedFileCommand.CanExecute(null));

    vm.SelectedCommitFile = vm.CommitFiles.First(f => f.FilePath == "analysis.ipynb");
    vm.SelectedCommitFile = vm.CommitFiles.First(f => f.FilePath == "notes.txt");   // quick changes: the last one wins
    await WaitFor(() => !vm.IsCommitDiffLoading);
    Check("quick file changes: the last pick wins", vm.CommitDiff?.FilePath == "notes.txt");

    vm.SelectedCommit = vm.History.First(c => c.Hash == v1);
    await WaitFor(() => !vm.IsCommitDiffLoading && vm.CommitDiff != null);
    Check("another version: its own first file and changes", vm.CommitDiff?.FilePath == vm.CommitFiles.First().FilePath
          && vm.CommitFiles.Any(f => f.FilePath == "old.txt"), vm.CommitDiff?.Summary ?? "");

    vm.SelectedCommit = null;
    await WaitFor(() => !vm.IsCommitDiffLoading);
    Check("no version picked -> no comparison", vm.CommitDiff is null && !vm.HasSelectedCommitFile && !vm.HasCommitDiffLines);

    // ---------- demo data (mock) ----------
    var demo = NewVm(new MockRepositoryManager());
    await demo.InitializeDashboardAsync(@"C:\Demo\Thesis");
    demo.SelectedCommit = demo.History.First();
    await WaitFor(() => !demo.IsCommitDiffLoading && demo.CommitDiff != null);
    Check("demo: a version shows a comparison", demo.CommitDiff != null && demo.CommitDiff.Summary.Length > 0, demo.CommitDiff?.Summary ?? "");
}
catch (Exception ex)
{
    Check("no unexpected error", false, ex.ToString());
}
finally
{
    try
    {
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(f, FileAttributes.Normal);   // Git's object files are read-only
        }
        Directory.Delete(root, true);
    }
    catch
    {
        // a leftover temp folder is harmless
    }
}

Console.WriteLine($"{pass} passed, {fail} failed.");
return fail == 0 ? 0 : 1;

using System.IO;
using Ventrail.Models;
using Ventrail.Services.Contracts;
using Ventrail.Services.Implementations;
using Ventrail.Services.Mock;
using Ventrail.ViewModels;

// Files page: new folder, rename, move and delete inside the repository, and the ViewModel that
// explains each item in context. Deleting sends a few tiny test files to the Recycle Bin.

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
string Expect(Action a)
{
    try
    {
        a();
        return "<no exception>";
    }
    catch (VentrailException ex)
    {
        return ex.Message;
    }
    catch (Exception ex)
    {
        return $"<wrong {ex.GetType().Name}: {ex.Message}>";
    }
}
async Task WaitFor(Func<bool> cond)
{
    for (int i = 0; i < 100 && !cond(); i++)
    {
        await Task.Delay(50);
    }
}

var roots = new List<string>();
string NewRoot()
{
    string r = Path.Combine(Path.GetTempPath(), "ventrail-files-" + Guid.NewGuid().ToString("N")[..6]);
    Directory.CreateDirectory(r);
    roots.Add(r);
    return r;
}

try
{
    // ===================== FileManager =====================
    string root = NewRoot();
    string P(string rel) => Path.Combine(root, rel.Replace('/', '\\'));
    void Put(string rel, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(P(rel))!);
        File.WriteAllText(P(rel), text);
    }
    Directory.CreateDirectory(P(".git"));
    Put(".git/config", "[core]");
    Put("report.txt", "hello");
    Put("docs/a.txt", "a");
    Put("docs/sub/b.txt", "b");

    Console.WriteLine("--- new folder ---");
    Check("folder at the top", FileManager.CreateFolder(root, "", "drafts") == "drafts" && Directory.Exists(P("drafts")));
    Check("folder inside a folder", FileManager.CreateFolder(root, "docs", "images") == "docs/images" && Directory.Exists(P("docs/images")));
    Check("name already used -> refused", Expect(() => FileManager.CreateFolder(root, "", "drafts")).Contains("already something called"));
    Check("spaces around the name are trimmed", FileManager.CreateFolder(root, "", "  spaced  ") == "spaced");

    Console.WriteLine("--- names Windows won't take ---");
    foreach (var (bad, why) in new[] { ("", "type a name"), ("a/b", "characters"), ("what?", "characters"), ("CON", "keeps for itself"),
                                       ("lpt1.txt", "keeps for itself"), ("end.", "ends with a dot"), (".git", "Git's own folder"), ("..", "can't be used") })
    {
        string msg = Expect(() => FileManager.CreateFolder(root, "", bad));
        Check($"\"{bad}\" refused with a reason", msg.Contains(why), msg);
    }

    Console.WriteLine("--- rename ---");
    Check("file renamed, content kept", FileManager.Rename(root, "report.txt", "final report.txt") == "final report.txt"
          && File.ReadAllText(P("final report.txt")) == "hello" && !File.Exists(P("report.txt")));
    Check("folder renamed with its files", FileManager.Rename(root, "docs/sub", "chapter") == "docs/chapter" && File.Exists(P("docs/chapter/b.txt")));
    Check("only capitals changed (notes -> Notes)", FileManager.Rename(root, "drafts", "Drafts") == "Drafts"
          && new DirectoryInfo(P("Drafts")).Parent!.GetDirectories().Any(d => d.Name == "Drafts"));
    Check("same name -> nothing to do", FileManager.Rename(root, "final report.txt", "final report.txt") == "final report.txt");
    Check("onto an existing name -> refused", Expect(() => FileManager.Rename(root, "docs/a.txt", "chapter")).Contains("already something called"));
    Check("missing file -> friendly", Expect(() => FileManager.Rename(root, "ghost.txt", "x.txt")).Contains("no longer exists"));

    Console.WriteLine("--- move ---");
    Check("file into a folder", FileManager.Move(root, "final report.txt", "docs") == "docs/final report.txt" && File.Exists(P("docs/final report.txt")));
    Check("back to the top level", FileManager.Move(root, "docs/final report.txt", "") == "final report.txt" && File.Exists(P("final report.txt")));
    Check("folder into a folder", FileManager.Move(root, "spaced", "Drafts") == "Drafts/spaced" && Directory.Exists(P("Drafts/spaced")));
    Check("folder into itself -> refused", Expect(() => FileManager.Move(root, "docs", "docs")).Contains("into itself"));
    Check("folder into its own folder -> refused", Expect(() => FileManager.Move(root, "docs", "docs/chapter")).Contains("into itself"));
    Check("already there -> refused", Expect(() => FileManager.Move(root, "docs/a.txt", "docs")).Contains("already in"));
    Put("Drafts/a.txt", "other a");
    Check("same name in the target -> refused, nothing overwritten", Expect(() => FileManager.Move(root, "docs/a.txt", "Drafts")).Contains("already something called")
          && File.ReadAllText(P("Drafts/a.txt")) == "other a" && File.Exists(P("docs/a.txt")));

    Console.WriteLine("--- staying inside the repository ---");
    string outside = Path.Combine(Path.GetDirectoryName(root)!, "ventrail-outside-" + Guid.NewGuid().ToString("N")[..6] + ".txt");
    File.WriteAllText(outside, "not yours");
    Check("..\\ path refused", Expect(() => FileManager.Delete(root, "../" + Path.GetFileName(outside))).Contains("inside the open repository") && File.Exists(outside));
    File.Delete(outside);
    Check("absolute path refused", Expect(() => FileManager.Rename(root, @"C:\Windows\win.ini", "x.ini")).Contains("inside the open repository"));
    Check(".git can't be touched", Expect(() => FileManager.Delete(root, ".git/config")).Contains(".git") && File.Exists(P(".git/config")));
    Check(".git folder itself can't be moved", Expect(() => FileManager.Move(root, ".git", "docs")).Contains(".git"));
    Check("can't create inside .git", Expect(() => FileManager.CreateFolder(root, ".git", "x")).Contains(".git"));
    Check("the repository folder itself is refused", Expect(() => FileManager.Delete(root, "")).Contains("repository folder itself"));

    Console.WriteLine("--- folders for 'Move to...' ---");
    var folders = FileManager.ListFolders(root);
    Check("all folders, forward slashes, no .git", folders.Contains("docs/chapter") && folders.Contains("Drafts/spaced") && !folders.Any(f => f.StartsWith(".git")),
          string.Join(", ", folders));

    Console.WriteLine("--- delete (Recycle Bin) ---");
    using (new FileStream(P("docs/a.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
    {
        Check("file open in another program -> rename refused", Expect(() => FileManager.Rename(root, "docs/a.txt", "z.txt")).Contains("open in another program"));
        Check("  ...delete refused, file kept", Expect(() => FileManager.Delete(root, "docs/a.txt")).Contains("open in another program") && File.Exists(P("docs/a.txt")));
        Check("  ...folder delete refused before anything moves", Expect(() => FileManager.Delete(root, "docs")).Contains("open in another program")
              && File.Exists(P("docs/chapter/b.txt")));
    }
    string went = FileManager.Delete(root, "final report.txt");
    Check("file -> Recycle Bin", went == SafeDelete.RecycleBin && !File.Exists(P("final report.txt")), went);
    File.SetAttributes(P("docs/chapter/b.txt"), FileAttributes.ReadOnly);
    went = FileManager.Delete(root, "docs");
    Check("folder with a read-only file -> Recycle Bin", went == SafeDelete.RecycleBin && !Directory.Exists(P("docs")), went);

    // ===================== Files page (real repository) =====================
    Console.WriteLine("--- Files page ---");
    string repoRoot = NewRoot();
    string R(string rel) => Path.Combine(repoRoot, rel.Replace('/', '\\'));
    void Write(string rel, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(R(rel))!);
        File.WriteAllText(R(rel), text);
    }
    var rm = new RepositoryManager();
    rm.InitRepository(repoRoot);
    Write("notes.txt", "one\n");
    Write("docs/a.txt", "a\n");
    Write("docs/b.txt", "b\n");
    rm.StageAll();
    rm.Commit("First", "Tester");
    Write("docs/a.txt", "a changed\n");   // saved, with unsaved changes
    Write("new.txt", "brand new\n");      // never saved

    MainDashboardViewModel NewVm(IRepositoryManager repo) => new(repo,
        new IntelligentStorageEngine(@"C:\nope.zip"), new MockNetworkNodeCoordinator(), new SpecializedFileHandler(),
        new InMemoryRecentRepositoryStore(), true);
    var vm = NewVm(rm);
    await vm.InitializeDashboardAsync(repoRoot);
    FolderNode? Node(string path) => Flatten(vm.WorkspaceTree).FirstOrDefault(n => n.RelativePath == path);
    static IEnumerable<FolderNode> Flatten(IEnumerable<FolderNode> nodes) => nodes.SelectMany(n => new[] { n }.Concat(Flatten(n.Children)));

    // Starts a command that opens the dialog, answers it, and waits for the command to finish.
    async Task Answer(Task command, Action? fill = null, bool confirm = true)
    {
        await WaitFor(() => vm.IsDialogOpen);
        fill?.Invoke();
        if (confirm)
        {
            vm.ConfirmDialogCommand.Execute(null);
        }
        else
        {
            vm.CancelDialogCommand.Execute(null);
        }
        await command;
    }

    vm.NavigateToFilesCommand.Execute(null);
    Check("sidebar 'Files' opens the Files page", vm.CurrentPage == AppPage.Files);
    Check("tree uses forward slashes like the rest of Ventrail", Node("docs/a.txt") != null);
    Check("file actions available for a real folder", vm.CanManageFiles && vm.NewFolderCommand.CanExecute(null));
    Check("nothing selected -> rename/delete off", !vm.RenameNodeCommand.CanExecute(null) && !vm.DeleteNodeCommand.CanExecute(null));

    Console.WriteLine("--- context for the selected item ---");
    vm.SelectedNode = Node("notes.txt");
    Check("saved, unchanged file", vm.SelectedNodeStatus == "Saved: no changes since the last version" && vm.SelectedNodeHint.Contains("History"),
          vm.SelectedNodeStatus);
    Check("  ...size and date shown", vm.SelectedNodeInfo.Contains("B · last changed"), vm.SelectedNodeInfo);
    Check("  ...no 'See what changed'", !vm.ShowNodeChangesCommand.CanExecute(null));
    vm.SelectedNode = Node("new.txt");
    Check("never-saved file", vm.SelectedNodeStatus.StartsWith("New") && vm.SelectedNodeHint.Contains("save a version"), vm.SelectedNodeStatus);
    vm.SelectedNode = Node("docs/a.txt");
    Check("changed file", vm.SelectedNodeStatus == "Changed since the last saved version" && vm.ShowNodeChangesCommand.CanExecute(null));
    vm.ShowNodeChangesCommand.Execute(null);
    Check("'See what changed' opens it on the Changes page", vm.CurrentPage == AppPage.Staging && vm.SelectedFile?.FilePath == "docs/a.txt");
    vm.CurrentPage = AppPage.Files;
    vm.SelectedNode = Node("docs");
    Check("folder: counts unsaved changes inside", vm.SelectedNodeStatus == "1 file(s) inside have unsaved changes", vm.SelectedNodeStatus);
    Check("  ...and its contents", vm.SelectedNodeInfo == "2 file(s), 0 folder(s)", vm.SelectedNodeInfo);

    Console.WriteLine("--- new folder ---");
    vm.SelectedNode = null;
    await Answer(vm.NewFolderCommand.ExecuteAsync(null), confirm: false);
    Check("cancel -> nothing created", Directory.GetDirectories(repoRoot).Length == 2, string.Join(",", Directory.GetDirectories(repoRoot).Select(Path.GetFileName)));
    var task = vm.NewFolderCommand.ExecuteAsync(null);
    await WaitFor(() => vm.IsDialogOpen);
    Check("dialog asks for a name, pre-filled", vm.IsDialogInputVisible && vm.DialogInput == "New folder" && vm.DialogTitle == "New folder");
    await Answer(task, () => vm.DialogInput = "drafts");
    Check("folder created at the top", Directory.Exists(R("drafts")));
    Check("  ...shown in the tree and selected", Node("drafts") is { IsSelected: true } && vm.SelectedNode?.RelativePath == "drafts");
    Check("  ...explains that Git needs a file in it", vm.SelectedNodeHint.Contains("only once it contains a file"), vm.SelectedNodeHint);
    vm.SelectedNode = Node("docs/b.txt");
    await Answer(vm.NewFolderCommand.ExecuteAsync(null), () => vm.DialogInput = "figures");
    Check("with a file selected: created next to it", Directory.Exists(R("docs/figures")) && Node("docs")!.IsExpanded);
    vm.SelectedNode = null;
    await Answer(vm.NewFolderCommand.ExecuteAsync(null), () => vm.DialogInput = "bad|name");
    Check("bad name -> friendly error, nothing created", vm.StatusText.Contains("can't contain") && !Directory.GetDirectories(repoRoot).Any(d => d.Contains("bad")),
          vm.StatusText);

    Console.WriteLine("--- rename ---");
    vm.SelectedNode = Node("notes.txt");
    await Answer(vm.RenameNodeCommand.ExecuteAsync(null), () => vm.DialogInput = "notes v2.txt");
    Check("renamed on disk", File.Exists(R("notes v2.txt")) && !File.Exists(R("notes.txt")));
    Check("  ...selected under its new name", vm.SelectedNode?.RelativePath == "notes v2.txt");
    Check("  ...shows up on the Changes page", vm.Changes.Any(c => c.FilePath == "notes v2.txt"), string.Join(",", vm.Changes.Select(c => $"{c.FilePath}:{c.TrackStatus}")));
    Check("  ...toast says to save a version", vm.ToastMessage.Contains("Save a version"), vm.ToastMessage);

    vm.SelectedNode = Node("new.txt");
    task = vm.RenameNodeCommand.ExecuteAsync(null);
    await WaitFor(() => vm.IsDialogOpen);
    vm.DialogInput = "new.md";
    vm.ConfirmDialogCommand.Execute(null);
    await WaitFor(() => vm.IsDialogOpen && vm.DialogTitle == "Change the file type?");
    Check("changing the file type asks first", vm.DialogTitle == "Change the file type?" && vm.DialogMessage.Contains("\".txt\" to \".md\""), vm.DialogMessage);
    vm.CancelDialogCommand.Execute(null);
    await task;
    Check("  ...'Go back' keeps the old name", File.Exists(R("new.txt")) && !File.Exists(R("new.md")));

    Console.WriteLine("--- move ---");
    vm.SelectedNode = Node("notes v2.txt");
    task = vm.MoveNodeCommand.ExecuteAsync(null);
    await WaitFor(() => vm.IsDialogOpen);
    Check("folders offered, not where it already is", vm.HasDialogChoices && vm.DialogChoices.Contains("drafts") && vm.DialogChoices.Contains("docs/figures")
          && !vm.DialogChoices.Contains(MainDashboardViewModel.TopLevelChoice), string.Join(", ", vm.DialogChoices));
    await Answer(task, () => vm.DialogChoice = "drafts");
    Check("moved into the folder", File.Exists(R("drafts/notes v2.txt")) && !File.Exists(R("notes v2.txt")));
    Check("  ...its folder opened and the file selected", Node("drafts")!.IsExpanded && vm.SelectedNode?.RelativePath == "drafts/notes v2.txt");
    task = vm.MoveNodeCommand.ExecuteAsync(null);
    await WaitFor(() => vm.IsDialogOpen);
    Check("from a folder: the top level is offered", vm.DialogChoices.Contains(MainDashboardViewModel.TopLevelChoice));
    await Answer(task, () => vm.DialogChoice = MainDashboardViewModel.TopLevelChoice);
    Check("  ...moved back to the top", File.Exists(R("notes v2.txt")));
    vm.SelectedNode = Node("docs");
    task = vm.MoveNodeCommand.ExecuteAsync(null);
    await WaitFor(() => vm.IsDialogOpen);
    Check("a folder is never offered itself or its own folders", !vm.DialogChoices.Any(c => c == "docs" || c.StartsWith("docs/")), string.Join(", ", vm.DialogChoices));
    await Answer(task, confirm: false);
    Check("  ...cancel moves nothing", Directory.Exists(R("docs")));

    Console.WriteLine("--- delete ---");
    vm.SelectedNode = Node("new.txt");
    task = vm.DeleteNodeCommand.ExecuteAsync(null);
    await WaitFor(() => vm.IsDialogOpen);
    Check("never-saved file: warns the Recycle Bin copy may be the only one", vm.DialogMessage.Contains("isn't in any saved version"), vm.DialogMessage);
    await Answer(task, confirm: false);
    Check("  ...cancel keeps it", File.Exists(R("new.txt")));
    vm.SelectedNode = Node("docs/a.txt");
    task = vm.DeleteNodeCommand.ExecuteAsync(null);
    await WaitFor(() => vm.IsDialogOpen);
    Check("saved file with unsaved changes: says History has the saved copy, not the changes",
          vm.DialogMessage.Contains("History") && vm.DialogMessage.Contains("unsaved changes"), vm.DialogMessage);
    await Answer(task);
    Check("  ...deleted (to the Recycle Bin)", !File.Exists(R("docs/a.txt")) && vm.ToastMessage.Contains(SafeDelete.RecycleBin), vm.ToastMessage);
    Check("  ...shows as deleted on the Changes page", vm.Changes.Any(c => c.FilePath == "docs/a.txt" && c.TrackStatus == "Deleted"));
    Check("  ...nothing selected afterwards", vm.SelectedNode is null);
    vm.SelectedNode = Node("notes v2.txt");
    task = vm.DeleteNodeCommand.ExecuteAsync(null);
    await WaitFor(() => vm.IsDialogOpen);
    Check("renamed-but-unsaved file: 'not under this name' (the old name is still in History)",
          vm.DialogMessage.Contains("under this name"), vm.DialogMessage);
    await Answer(task, confirm: false);

    Console.WriteLine("--- the button above the comparison says what it does ---");
    Write("docs/b.txt", "b edited\n");
    await vm.RefreshCommand.ExecuteAsync(null);
    FileAsset Change(string path) => vm.Changes.First(c => c.FilePath == path);
    Check("edited file -> 'Undo changes' (red)", Change("docs/b.txt") is { UndoLabel: "Undo changes", IsUndoDestructive: true });
    Check("new file -> 'Remove' (red)", Change("new.txt") is { UndoLabel: "Remove", IsUndoDestructive: true });
    Check("deleted file -> 'Restore file' (not red)", Change("docs/a.txt") is { UndoLabel: "Restore file", IsUndoDestructive: false }
          && Change("docs/a.txt").UndoTip.StartsWith("Bring this file back"));
    Check("renamed file -> 'Undo rename'", new FileAsset { TrackStatus = "Renamed" }.UndoLabel == "Undo rename");

    vm.SelectedFile = Change("docs/a.txt");
    task = vm.DiscardSelectedFileCommand.ExecuteAsync(null);
    await WaitFor(() => vm.IsDialogOpen);
    Check("restoring asks 'Restore file?', never 'Discard'", vm.DialogTitle == "Restore file?" && vm.DialogConfirmText == "Restore"
          && !vm.DialogMessage.Contains("iscard"), $"{vm.DialogTitle} / {vm.DialogConfirmText}");
    await Answer(task);
    Check("  ...the deleted file is back", File.ReadAllText(R("docs/a.txt")) == "a\n" && vm.ToastMessage.StartsWith("Restored a.txt."), vm.ToastMessage);

    vm.SelectedFile = Change("docs/b.txt");
    task = vm.DiscardSelectedFileCommand.ExecuteAsync(null);
    await WaitFor(() => vm.IsDialogOpen);
    Check("undoing edits asks 'Undo your changes?'", vm.DialogTitle == "Undo your changes?" && vm.DialogConfirmText == "Undo changes");
    await Answer(task);
    Check("  ...edits gone, old copy in the Recycle Bin", File.ReadAllText(R("docs/b.txt")) == "b\n"
          && vm.ToastMessage == "Undid your changes to b.txt. The old copy is in the Recycle Bin.", vm.ToastMessage);

    vm.SelectedFile = Change("new.txt");
    task = vm.DiscardSelectedFileCommand.ExecuteAsync(null);
    await WaitFor(() => vm.IsDialogOpen);
    Check("removing a new file asks 'Remove this new file?'", vm.DialogTitle == "Remove this new file?" && vm.DialogConfirmText == "Remove");
    await Answer(task, confirm: false);
    Check("  ...cancel keeps it", File.Exists(R("new.txt")));

    Console.WriteLine("--- scanning keeps the tree as it was ---");
    Node("docs")!.IsExpanded = true;
    vm.SelectedNode = Node("docs/b.txt");
    await vm.RefreshCommand.ExecuteAsync(null);
    Check("open folders stay open, selection kept", Node("docs")!.IsExpanded && vm.SelectedNode?.RelativePath == "docs/b.txt" && Node("docs/b.txt")!.IsSelected);

    Console.WriteLine("--- demo data ---");
    var demo = NewVm(new MockRepositoryManager());
    await demo.InitializeDashboardAsync(@"C:\Demo\Thesis");
    demo.SelectedNode = Flatten(demo.WorkspaceTree).First(n => !n.IsFolder);
    Check("demo: file actions switched off (no real folder)", !demo.CanManageFiles && !demo.NewFolderCommand.CanExecute(null)
          && !demo.DeleteNodeCommand.CanExecute(null));
    Check("demo: status still explained", demo.SelectedNodeStatus.Length > 0, demo.SelectedNodeStatus);
}
catch (Exception ex)
{
    Check("no unexpected error", false, ex.ToString());
}
finally
{
    foreach (string r in roots)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(r, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(f, FileAttributes.Normal);   // Git's object files are read-only
            }
            Directory.Delete(r, true);
        }
        catch
        {
            // a leftover temp folder is harmless
        }
    }
}

Console.WriteLine($"{pass} passed, {fail} failed.");
return fail == 0 ? 0 : 1;

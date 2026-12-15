using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ventrail.Models;
using Ventrail.Services.Implementations;

namespace Ventrail.ViewModels;

/// <summary>
/// The Files page: the repository's files and folders as a tree, with New folder, Rename, Move,
/// Delete (to the Recycle Bin), Open and Show in Explorer. The panel beside the tree explains the
/// selected item in context: whether it has unsaved changes, whether History can bring it back,
/// and what a rename or delete will mean for the next version.
/// </summary>
public partial class MainDashboardViewModel
{
    // Shown in "Move to..." for the repository's top level.
    public const string TopLevelChoice = "(top of the repository)";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedNode), nameof(SelectedNodeChange), nameof(SelectedNodeStatus),
                              nameof(SelectedNodeInfo), nameof(SelectedNodeHint))]
    [NotifyCanExecuteChangedFor(nameof(RenameNodeCommand), nameof(MoveNodeCommand), nameof(DeleteNodeCommand),
                                nameof(OpenNodeCommand), nameof(ShowNodeInExplorerCommand), nameof(ShowNodeChangesCommand))]
    private FolderNode? _selectedNode;

    public bool HasSelectedNode => SelectedNode is not null;

    // Demo mode has no real folder on disk, so the file actions are switched off there.
    public bool CanManageFiles => HasRepo && Directory.Exists(CurrentDirectory);

    // ---------- context for the selected item ----------

    // The selected file's entry on the Changes page, if it has unsaved changes.
    public FileAsset? SelectedNodeChange => SelectedNode is { IsFolder: false } node
        ? Changes.FirstOrDefault(c => c.FilePath == node.RelativePath)
        : null;

    public string SelectedNodeStatus
    {
        get
        {
            if (SelectedNode is not { } node)
            {
                return string.Empty;
            }
            if (node.IsFolder)
            {
                int changed = ChangesUnder(node.RelativePath).Count();
                return changed > 0 ? $"{changed} file(s) inside have unsaved changes"
                     : HasSavedVersionSafe(node.RelativePath) ? "Saved: nothing inside has changed since the last version"
                     : "Not in any version yet";
            }
            return SelectedNodeChange?.TrackStatus switch
            {
                "Added" => "New: not saved in a version yet",
                "Modified" => "Changed since the last saved version",
                "Renamed" => "Renamed: the new name isn't saved in a version yet",
                { } other => $"{other} since the last saved version",
                null => HasSavedVersionSafe(node.RelativePath) ? "Saved: no changes since the last version"
                      : "Not tracked (for example left out by .gitignore)"
            };
        }
    }

    // "12 KB · last changed 14 Dec 2026, 10:05" or "3 files, 1 folder".
    public string SelectedNodeInfo
    {
        get
        {
            if (SelectedNode is not { } node || !CanManageFiles)
            {
                return string.Empty;
            }
            try
            {
                string full = NodeFullPath(node);
                if (node.IsFolder)
                {
                    var dir = new DirectoryInfo(full);
                    int files = dir.EnumerateFiles().Count(), folders = dir.EnumerateDirectories().Count();
                    return $"{files} file(s), {folders} folder(s)";
                }
                var info = new FileInfo(full);
                return $"{FileAsset.FormatSize(info.Length)} · last changed {info.LastWriteTime:d MMM yyyy, HH:mm}";
            }
            catch (Exception)
            {
                return string.Empty;   // gone or unreadable: the status line already says enough
            }
        }
    }

    // One tip that fits the item's situation.
    public string SelectedNodeHint
    {
        get
        {
            if (SelectedNode is not { } node)
            {
                return string.Empty;
            }
            if (node.IsFolder)
            {
                return ChangesUnder(node.RelativePath).Any()
                    ? "Renaming or moving this folder also moves its unsaved changes. Nothing is lost."
                    : HasSavedVersionSafe(node.RelativePath)
                        ? "After a rename or move, save a version so History records the new place."
                        : "Git saves a folder only once it contains a file. Add one, then save a version.";
            }
            return SelectedNodeChange?.TrackStatus switch
            {
                "Added" => "Tick it on the Changes page and save a version, so Ventrail can bring it back later.",
                null when HasSavedVersionSafe(node.RelativePath) =>
                    "Older copies are on the History page: pick a version, then this file, to compare or restore it.",
                null => "Ventrail doesn't track this file, so renaming or deleting it won't show up in Changes.",
                _ => "See exactly what changed on the Changes page, then save a version to keep it."
            };
        }
    }

    // ---------- commands ----------

    private bool CanEditFiles() => CanManageFiles && !IsBusy;
    private bool CanEditNode() => CanEditFiles() && SelectedNode is not null;
    private bool CanOpenNode() => CanManageFiles && SelectedNode is not null;

    [RelayCommand(CanExecute = nameof(CanEditFiles))]
    private async Task NewFolderAsync()
    {
        // In the selected folder, or next to the selected file, or at the top.
        string parent = SelectedNode is not { } node ? string.Empty
                      : node.IsFolder ? node.RelativePath : ParentOf(node.RelativePath);
        string? name = await AskForTextAsync("New folder", $"Create a folder in {Where(parent)}.", "New folder", "Create", "");
        if (name is null)
        {
            return;
        }
        string root = CurrentDirectory;
        await RunFileActionAsync("Creating folder...", () => FileManager.CreateFolder(root, parent, name),
            created => $"Created folder {created}. It shows in Changes once you put a file in it.");
    }

    [RelayCommand(CanExecute = nameof(CanEditNode))]
    private async Task RenameNodeAsync()
    {
        var node = SelectedNode!;
        string kind = node.IsFolder ? "folder" : "file";
        string? name = await AskForTextAsync($"Rename {kind}", $"New name for \"{node.Name}\":", node.Name, "Rename", "");
        if (name is null || name == node.Name)
        {
            return;
        }

        // Changing ".docx" to ".txt" is usually a slip: say what it means before doing it.
        string oldExt = Path.GetExtension(node.Name), newExt = Path.GetExtension(name);
        if (!node.IsFolder && !string.Equals(oldExt, newExt, StringComparison.OrdinalIgnoreCase) &&
            !await AskAsync("Change the file type?",
                $"The name changes the file type from {ExtLabel(oldExt)} to {ExtLabel(newExt)}. " +
                "The file's content stays the same, so it may stop opening in its usual app.",
                "Change it", "Go back", ""))
        {
            return;
        }

        string root = CurrentDirectory, from = node.RelativePath;
        bool tracked = HasSavedVersionSafe(from);
        await RunFileActionAsync("Renaming...", () => FileManager.Rename(root, from, name),
            _ => $"Renamed {node.Name} to {name}." + (tracked ? " Save a version to keep the new name in History." : ""));
    }

    [RelayCommand(CanExecute = nameof(CanEditNode))]
    private async Task MoveNodeAsync()
    {
        var node = SelectedNode!;
        string root = CurrentDirectory, from = node.RelativePath, parent = ParentOf(from);
        var folders = await Background(() => FileManager.ListFolders(root));

        // Not where it already is, and a folder never into itself.
        var choices = new List<string>();
        if (parent.Length > 0)
        {
            choices.Add(TopLevelChoice);
        }
        choices.AddRange(folders.Where(f => f != parent && !(node.IsFolder && IsSameOrUnder(f, from))));
        if (choices.Count == 0)
        {
            ShowToast("There's no other folder to move this to. Create one first with New folder.", ToastKind.Info);
            return;
        }

        string? target = await AskToChooseAsync($"Move \"{node.Name}\"", "Choose the folder to move it into.", choices, "Move", "");
        if (target is null)
        {
            return;
        }
        string destination = target == TopLevelChoice ? string.Empty : target;
        await RunFileActionAsync("Moving...", () => FileManager.Move(root, from, destination),
            _ => $"Moved {node.Name} to {Where(destination)}.");
    }

    [RelayCommand(CanExecute = nameof(CanEditNode))]
    private async Task DeleteNodeAsync()
    {
        var node = SelectedNode!;
        string root = CurrentDirectory, path = node.RelativePath;
        bool saved = HasSavedVersionSafe(path);
        int unsaved = node.IsFolder
            ? ChangesUnder(path).Count(c => c.TrackStatus != "Deleted")
            : SelectedNodeChange is { TrackStatus: not "Deleted" } ? 1 : 0;

        // Say what can and can't be brought back for this particular item.
        string what = node.IsFolder ? $"The folder \"{node.Name}\" and everything in it" : $"\"{node.Name}\"";
        string safety = !saved
            ? "It isn't in any saved version under this name, so the Recycle Bin copy may be the only copy."
            : unsaved > 0
                ? $"Saved versions stay in History, but {(node.IsFolder ? $"{unsaved} file(s) with unsaved changes" : "its unsaved changes")} " +
                  "will only be in the Recycle Bin copy."
                : "Its saved versions stay in History, so you can also bring it back from there.";
        // With "Ask before deleting" turned off in Settings, Ventrail still asks when the
        // Recycle Bin copy would be the only copy, or when unsaved changes would be thrown away.
        bool mustAsk = ConfirmBeforeDelete || !saved || unsaved > 0;
        if (mustAsk && !await AskAsync($"Delete {(node.IsFolder ? "folder" : "file")}?",
                $"{what} will go to the Recycle Bin.\n\n{safety}", "Delete", "Cancel", ""))
        {
            return;
        }

        await RunFileActionAsync("Deleting...", () => FileManager.Delete(root, path),
            wentTo => $"{node.Name} was moved to {wentTo}." + (saved ? " Save a version to record the deletion." : ""),
            selectResult: false);
    }

    [RelayCommand(CanExecute = nameof(CanOpenNode))]
    private void OpenNode()
    {
        string full = NodeFullPath(SelectedNode!);
        if (SelectedNode!.IsFolder)
        {
            StartShell("explorer.exe", $"\"{full}\"", "File Explorer");
        }
        else
        {
            OpenInUsualApp(full);
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenNode))]
    private void ShowNodeInExplorer()
    {
        StartShell("explorer.exe", $"/select,\"{NodeFullPath(SelectedNode!)}\"", "File Explorer");
    }

    // "See changes": jump to the Changes page with this file selected.
    [RelayCommand(CanExecute = nameof(CanShowNodeChanges))]
    private void ShowNodeChanges()
    {
        SelectedFile = SelectedNodeChange;
        CurrentPage = AppPage.Staging;
    }

    private bool CanShowNodeChanges() => SelectedNodeChange is not null;

    [RelayCommand]
    private void NavigateToFiles()
    {
        CurrentPage = AppPage.Files;
    }

    // ---------- helpers ----------

    // Runs one file action, then rescans so Changes, History and the tree all show the result,
    // and selects the item where it now is.
    private Task RunFileActionAsync(string busyText, Func<string> action, Func<string, string> describe, bool selectResult = true)
    {
        return RunBusyAsync(busyText, async () =>
        {
            string result = await Background(action);
            string text = describe(result);
            await ReloadAsync();
            await RefreshTreeAsync(selectResult ? result : null);
            LogActivity(text);
            StatusText = text;
            ShowToast(text, ToastKind.Success);
        });
    }

    private IEnumerable<FileAsset> ChangesUnder(string folder) =>
        Changes.Where(c => IsSameOrUnder(c.FilePath, folder));

    private static bool IsSameOrUnder(string path, string folder) =>
        path == folder || path.StartsWith(folder + "/", StringComparison.Ordinal);

    private bool HasSavedVersionSafe(string path)
    {
        try
        {
            return _repo.HasSavedVersion(path);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private string NodeFullPath(FolderNode node) =>
        Path.Combine(CurrentDirectory, node.RelativePath.Replace('/', Path.DirectorySeparatorChar));

    private static string ParentOf(string path)
    {
        int slash = path.LastIndexOf('/');
        return slash < 0 ? string.Empty : path[..slash];
    }

    private static string Where(string folder) => folder.Length == 0 ? "the top of the repository" : $"\"{folder}\"";

    private static string ExtLabel(string ext) => ext.Length == 0 ? "no extension" : $"\"{ext}\"";

    // Opens a file in the app Windows uses for it; if none is set, Windows asks which app to use.
    private void OpenInUsualApp(string fullPath)
    {
        if (!File.Exists(fullPath))
        {
            ShowToast("This file is not on your computer any more, so it cannot be opened.", ToastKind.Error);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(fullPath) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            StartShell("rundll32.exe", $"shell32.dll,OpenAs_RunDLL \"{fullPath}\"", "the file");
        }
        catch (Exception ex)
        {
            ShowToast($"Could not open the file: {ex.Message}", ToastKind.Error);
        }
    }

    private void StartShell(string program, string arguments, string what)
    {
        try
        {
            Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowToast($"Could not open {what}: {ex.Message}", ToastKind.Error);
        }
    }
}

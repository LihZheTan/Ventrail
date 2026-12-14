using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ventrail.Models;
using Ventrail.Themes;

namespace Ventrail.ViewModels;

/// <summary>
/// Sidebar and page commands, the light/dark theme choice, the summary + description commit
/// fields and the comparison shown beside the changed files.
/// Still UI-free: App.xaml.cs applies the theme when CurrentTheme changes.
/// </summary>
public partial class MainDashboardViewModel
{
    // ---------- theme ----------

    [ObservableProperty] private AppTheme _currentTheme = AppTheme.System;

    [RelayCommand]
    private void SetTheme(AppTheme theme)
    {
        CurrentTheme = theme;
    }

    // ---------- commit box: summary (CommitMessage) + optional description ----------

    [ObservableProperty] private string _commitDescription = string.Empty;

    // "Commit to main" on the commit button.
    public string CommitButtonText => string.IsNullOrEmpty(BranchName) ? "Commit" : $"Commit to {BranchName}";
    partial void OnBranchNameChanged(string value) => OnPropertyChanged(nameof(CommitButtonText));

    // "Last scanned at 14:05" under "Scan for changes" in the toolbar.
    [ObservableProperty] private string _lastScanText = "Not scanned yet";

    // ---------- diff beside the changed files ----------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInlineDiffLines))]
    private FileDiff? _inlineDiff;

    [ObservableProperty] private bool _isInlineDiffLoading;

    public bool HasInlineDiffLines => InlineDiff?.CanShowLines == true;

    private int _diffRequest;

    private async Task LoadInlineDiffAsync(FileAsset? file)
    {
        int request = ++_diffRequest;   // a newer selection wins over a slower, older one
        if (file is null)
        {
            InlineDiff = null;
            return;
        }
        IsInlineDiffLoading = true;
        try
        {
            string path = file.FilePath;
            var diff = await Background(() => _repo.GetFileDiff(path));
            if (request == _diffRequest)
            {
                InlineDiff = diff;
            }
        }
        catch (Exception ex)
        {
            if (request == _diffRequest)
            {
                InlineDiff = new FileDiff { FilePath = file.FilePath, Message = $"Could not compare this file: {ex.Message}" };
            }
        }
        finally
        {
            if (request == _diffRequest)
            {
                IsInlineDiffLoading = false;
            }
        }
    }

    // ---------- History: what the selected version changed in the selected file ----------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCommitDiffLines))]
    private FileDiff? _commitDiff;

    [ObservableProperty] private bool _isCommitDiffLoading;

    public bool HasCommitDiffLines => CommitDiff?.CanShowLines == true;

    private int _commitDiffRequest;

    partial void OnSelectedCommitFileChanged(FileAsset? value) => _ = LoadCommitDiffAsync(value);

    private async Task LoadCommitDiffAsync(FileAsset? file)
    {
        int request = ++_commitDiffRequest;   // a newer selection wins over a slower, older one
        string? hash = SelectedCommit?.Hash;
        if (file is null || hash is null)
        {
            CommitDiff = null;
            IsCommitDiffLoading = false;
            return;
        }
        IsCommitDiffLoading = true;
        try
        {
            string path = file.FilePath;
            var diff = await Background(() => _repo.GetFileDiffInCommit(path, hash));
            if (request == _commitDiffRequest)
            {
                CommitDiff = diff;
            }
        }
        catch (Exception ex)
        {
            if (request == _commitDiffRequest)
            {
                CommitDiff = new FileDiff { FilePath = file.FilePath, Message = $"Could not compare this file: {ex.Message}" };
            }
        }
        finally
        {
            if (request == _commitDiffRequest)
            {
                IsCommitDiffLoading = false;
            }
        }
    }

    // ---------- menu commands ----------

    [RelayCommand]
    private void NavigateToWelcome()
    {
        CurrentPage = AppPage.Welcome;
    }

    [RelayCommand(CanExecute = nameof(CanUseRepo))]
    private void ShowInExplorer()
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{CurrentDirectory}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowToast($"Could not open File Explorer: {ex.Message}", ToastKind.Error);
        }
    }

    // ---------- the selected file: open it, or show it in File Explorer ----------

    // Full path of the selected file on disk, or null if it would fall outside the open folder.
    private string? SelectedFileFullPath()
    {
        if (SelectedFile is null || string.IsNullOrEmpty(CurrentDirectory))
        {
            return null;
        }
        string root = Path.GetFullPath(CurrentDirectory);
        string full = Path.GetFullPath(Path.Combine(root, SelectedFile.FilePath.Replace('/', Path.DirectorySeparatorChar)));
        string rootWithSlash = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return full.StartsWith(rootWithSlash, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    // A deleted file is no longer on disk, so there is nothing to open.
    private bool CanOpenSelectedFile() => SelectedFile is not null && SelectedFile.TrackStatus != "Deleted";

    // "Open file": opens the selected file in its usual app (Word, Notepad, Photos ...).
    [RelayCommand(CanExecute = nameof(CanOpenSelectedFile))]
    private void OpenSelectedFile()
    {
        string? path = SelectedFileFullPath();
        if (path is null || !File.Exists(path))
        {
            ShowToast("This file is not on your computer any more, so it cannot be opened.", ToastKind.Error);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // No app is set to open this kind of file: let Windows ask which app to use.
            try
            {
                Process.Start(new ProcessStartInfo("rundll32.exe", $"shell32.dll,OpenAs_RunDLL {path}") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ShowToast($"Could not open the file: {ex.Message}", ToastKind.Error);
            }
        }
        catch (Exception ex)
        {
            ShowToast($"Could not open the file: {ex.Message}", ToastKind.Error);
        }
    }

    // "Open file location": opens File Explorer with the selected file highlighted.
    // For a deleted file it opens the nearest folder that still exists.
    [RelayCommand(CanExecute = nameof(HasSelectedFile))]
    private void OpenSelectedFileLocation()
    {
        string? path = SelectedFileFullPath();
        if (path is null)
        {
            return;
        }
        try
        {
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
                return;
            }
            string? folder = Path.GetDirectoryName(path);
            while (folder is not null && !Directory.Exists(folder))
            {
                folder = Path.GetDirectoryName(folder);
            }
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder ?? CurrentDirectory}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowToast($"Could not open File Explorer: {ex.Message}", ToastKind.Error);
        }
    }

    // Help > User guide: the copy shipped next to Ventrail.exe, or docs/ in the source folder.
    [RelayCommand]
    private void OpenUserGuide()
    {
        string? guide = null;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null && guide is null; dir = dir.Parent)
        {
            foreach (string candidate in new[] { Path.Combine(dir.FullName, "USER_GUIDE.md"), Path.Combine(dir.FullName, "docs", "USER_GUIDE.md") })
            {
                if (File.Exists(candidate))
                {
                    guide = candidate;
                    break;
                }
            }
        }
        if (guide is null)
        {
            ShowToast("The user guide (USER_GUIDE.md) was not found next to Ventrail.", ToastKind.Error);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(guide) { UseShellExecute = true });
        }
        catch (Exception)
        {
            // No app is set to open .md files: show it in Notepad instead.
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{guide}\"") { UseShellExecute = true });
        }
    }

    [RelayCommand]
    private Task ShowAboutAsync()
    {
        return AskAsync(
        "About Ventrail",
        $"{AppVersion}\n\nVersion control for non-technical users, with an offline AI storage advisor and " +
        "peer-to-peer sharing on your local network.\n\nCapstone Project 2, Sunway University, by Tan Lih Zhe.\n" +
        "Built with .NET 8, WPF, LibGit2Sharp and ML.NET.",
        "OK", string.Empty, "");
    }
}

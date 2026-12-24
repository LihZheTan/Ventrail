using System;
using System.Collections.Generic;
using System.Linq;
using Ventrail.Models;
using Ventrail.Services.Contracts;

namespace Ventrail.Services.Mock;

/// <summary>
/// In-memory stand-in for RepositoryManager, filled with made-up data, so the app can be shown
/// without touching a real folder. Used when Ventrail is started with "--demo".
/// </summary>
public class MockRepositoryManager : IRepositoryManager
{
    private readonly List<FileAsset> _workingChanges;
    private readonly Dictionary<string, List<FileAsset>> _filesByCommit = new();

    public string RepoPath { get; private set; } = string.Empty;
    public List<CommitNode> CommitHistory { get; private set; } = new();
    public bool IsRepositoryOpen => !string.IsNullOrEmpty(RepoPath);

    public MockRepositoryManager()
    {
        // A believable non-technical scenario: a student's thesis folder.
        _workingChanges = new List<FileAsset>
        {
            File("Chapter3_Methodology.docx", "Modified", 482_000),
            File("figures/flowchart_v2.png", "Added", 1_250_000),
            File("data/survey_results.xlsx", "Modified", 96_500),
            File("notes/old_ideas.txt", "Deleted", 0),
            File("notes/todo.md", "Modified", 412),   // text file, so the comparison has lines to show
            File("slides/scan_sample.svs", "Added", 2_400_000_000), // large specialised file for AI demo later
            File("~$apter3_Methodology.docx", "Added", 162),          // Word's lock file: "junk" the app offers to ignore
            File("figures/Thumbs.db", "Added", 18_432),               // Windows' picture previews: junk too
        };

        AddCommit("Add literature review draft", "Tan Lih Zhe", DateTime.Now.AddDays(-6),
            File("Chapter2_Literature.docx", "Added", 350_000));
        AddCommit("Insert survey data and first charts", "Tan Lih Zhe", DateTime.Now.AddDays(-3),
            File("data/survey_results.xlsx", "Added", 90_000),
            File("figures/chart_age.png", "Added", 210_000));
        AddCommit("Fix references and formatting", "Tan Lih Zhe", DateTime.Now.AddHours(-20),
            File("Chapter2_Literature.docx", "Modified", 356_000));
    }

    public bool InitRepository(string path)
    {
        RepoPath = string.IsNullOrWhiteSpace(path) ? @"C:\Demo\Thesis" : path;
        return true;
    }

    public List<FileAsset> ScanWorkingDirectory()
    {
        return _workingChanges.Select(Clone).ToList();
    }

    public void Stage(string filePath)
    {
        SetStaged(filePath, true);
    }

    public void Unstage(string filePath)
    {
        SetStaged(filePath, false);
    }

    public void StageAll()
    {
        _workingChanges.ForEach(f => f.IsStaged = true);
    }

    public bool Commit(string message, string author)
    {
        // Demo-only test hook: a message starting with "!fail" simulates a disk error,
        // so the error state (red toast + activity log) can be shown in a presentation.
        if (message.TrimStart().StartsWith("!fail", StringComparison.OrdinalIgnoreCase))
        {
            throw new System.IO.IOException("Simulated disk error (demo mode)");
        }

        var staged = _workingChanges.Where(f => f.IsStaged).ToList();
        if (staged.Count == 0 || string.IsNullOrWhiteSpace(message))
        {
            return false;
        }

        AddCommit(message.Trim(), string.IsNullOrWhiteSpace(author) ? "Demo User" : author, DateTime.Now,
            staged.Select(Clone).ToArray());
        _workingChanges.RemoveAll(f => f.IsStaged);
        return true;
    }

    // A "received" version appears on top of the history.
    public ImportResult ImportVersionPackage(string packageFile, string headHash, string branch, string sourceName)
    {
        if (CommitHistory.Count > 0 && CommitHistory[0].Hash == headHash)
        {
            return new ImportResult(ImportOutcome.AlreadyUpToDate, headHash, $"refs/remotes/{sourceName}/{branch}");
        }

        AddCommit($"Update figures and Chapter 4 draft (from {sourceName})", "Lab partner", DateTime.Now.AddMinutes(-5),
            File("Chapter4_Results.docx", "Added", 512_000), File("figures/chart_age.png", "Modified", 214_000));
        CommitHistory[0].Hash = headHash;
        _filesByCommit[headHash] = _filesByCommit.Values.Last();
        return new ImportResult(ImportOutcome.Updated, headHash, $"refs/remotes/{sourceName}/{branch}");
    }

    public bool InitFromPackage(string folder, string packageFile, string headHash, string branch)
    {
        RepoPath = folder;
        _workingChanges.Clear();
        return true;
    }

    public List<CommitNode> GetCommitHistory()
    {
        return CommitHistory.ToList();
    }

    public string GetCurrentBranchName()
    {
        return "main";
    }

    public List<FileAsset> GetFilesInCommit(string commitHash)
    {
        return _filesByCommit.TryGetValue(commitHash, out var files) ? files.Select(Clone).ToList() : new();
    }

    public void RestoreFileFromCommit(string filePath, string commitHash)
    {
        if (_workingChanges.Any(f => f.FilePath == filePath))
        {
            return;
        }

        var original = GetFilesInCommit(commitHash).FirstOrDefault(f => f.FilePath == filePath);
        if (original is null)
        {
            return;
        }

        original.TrackStatus = "Modified";
        original.IsStaged = true;
        _workingChanges.Add(original);
    }

    public string? DiscardChanges(string filePath)
    {
        var file = _workingChanges.FirstOrDefault(f => f.FilePath == filePath);
        if (file is null)
        {
            return null;
        }

        _workingChanges.Remove(file);
        return file.TrackStatus == "Deleted" ? null : "the Recycle Bin";
    }

    public FileDiff GetFileDiff(string filePath)
    {
        var diff = new FileDiff { FilePath = filePath };
        if (filePath == "notes/todo.md")
        {
            diff.Lines = new List<DiffLine>
            {
                new() { Kind = DiffLineKind.Hunk, Text = "Around line 3" },
                new() { Kind = DiffLineKind.Context, Text = "## Chapter 3", OldLineNumber = 3, NewLineNumber = 3 },
                new() { Kind = DiffLineKind.Removed, Text = "- [ ] Write methodology draft", OldLineNumber = 4 },
                new() { Kind = DiffLineKind.Added, Text = "- [x] Write methodology draft", NewLineNumber = 4 },
                new() { Kind = DiffLineKind.Added, Text = "- [ ] Ask Dr Munirah to review section 3.2", NewLineNumber = 5 },
                new() { Kind = DiffLineKind.Context, Text = "- [ ] Redraw flowchart (Fig 3.4)", OldLineNumber = 5, NewLineNumber = 6 },
                new() { Kind = DiffLineKind.Context, Text = "", OldLineNumber = 6, NewLineNumber = 7 },
            };
            diff.LinesAdded = 2;
            diff.LinesRemoved = 1;
            diff.EditedParts.Add("Chapter 3");
        }
        else if (filePath.EndsWith(".docx", StringComparison.OrdinalIgnoreCase))
        {
            // What the real app shows for a Word document: its text, paragraph by paragraph.
            diff.Unit = "paragraph";
            diff.Note = "Word document: text compared paragraph by paragraph (formatting and pictures aren't compared)";
            diff.Lines = new List<DiffLine>
            {
                new() { Kind = DiffLineKind.Hunk, Text = "Around paragraph 12" },
                new() { Kind = DiffLineKind.Context, Text = "3.2 Data collection", OldLineNumber = 12, NewLineNumber = 12 },
                new() { Kind = DiffLineKind.Removed, Text = "A survey was sent to 80 students in March.", OldLineNumber = 13 },
                new() { Kind = DiffLineKind.Added, Text = "An online survey was sent to 120 students in March and April.", NewLineNumber = 13 },
                new() { Kind = DiffLineKind.Added, Text = "Responses were anonymous and stored on an encrypted drive.", NewLineNumber = 14 },
                new() { Kind = DiffLineKind.Context, Text = "3.3 Analysis", OldLineNumber = 14, NewLineNumber = 15 },
            };
            diff.LinesAdded = 2;
            diff.LinesRemoved = 1;
            diff.EditedParts.Add("3.2 Data collection");
        }
        else if (filePath.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            // What the real app shows for a spreadsheet: the cells that changed.
            diff.Note = "Excel workbook: 1 cell changed, 1 row added";
            diff.ChangeText = "1 cell changed, 1 row added";
            diff.Lines = new List<DiffLine>
            {
                new() { Kind = DiffLineKind.Hunk, Text = "Sheet \"Responses\", row 14" },
                new() { Kind = DiffLineKind.Removed, Text = "C14 (Score): 62.5", OldLineNumber = 14 },
                new() { Kind = DiffLineKind.Added, Text = "C14 (Score): 67.5", NewLineNumber = 14 },
                new() { Kind = DiffLineKind.Hunk, Text = "Sheet \"Responses\", row 21" },
                new() { Kind = DiffLineKind.Added, Text = "P20 | Business | 72.5", NewLineNumber = 21 },
            };
            diff.LinesAdded = 2;
            diff.LinesRemoved = 1;
        }
        else if (Implementations.RepositoryManager.IsPicture(filePath))
        {
            // Demo pictures: the app's own logo stands in for the old and new copies.
            var status = _workingChanges.FirstOrDefault(f => f.FilePath == filePath)?.TrackStatus ?? "Modified";
            byte[]? logo = DemoPicture("Ventrail.png"), mascot = DemoPicture("Mascot/explain.png");
            diff.OldImage = status == "Added" ? null : logo;
            diff.NewImage = status == "Deleted" ? null : status == "Added" ? logo : mascot;
            diff.Message = diff.IsPicture ? "The saved picture and the new one, side by side."
                         : "This kind of file (for example a video, a zip file or an older Office file) can't be " +
                           "compared line by line. You can still undo the changes to the whole file.";
        }
        else
        {
            diff.Message = "This kind of file (for example a video, a zip file or an older Office file) can't be " +
                           "compared line by line. You can still undo the changes to the whole file.";
        }
        return diff;
    }

    public FileDiff GetFileDiffInCommit(string filePath, string commitHash)
    {
        if (!GetFilesInCommit(commitHash).Any(f => f.FilePath == filePath))
        {
            return new FileDiff { FilePath = filePath, Message = $"\"{filePath}\" is not part of this version." };
        }
        if (filePath.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || filePath.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
        {
            FileDiff sample = GetFileDiff("notes/todo.md");   // the demo's one text comparison
            sample.FilePath = filePath;
            return sample;
        }
        return GetFileDiff(filePath);   // Word, pictures ...: "can't be compared line by line"
    }

    // Ignoring hides the matching changes, and .gitignore itself shows up as a new file.
    public bool IgnorePatterns(IEnumerable<string> patterns)
    {
        var set = new HashSet<string>(patterns);
        int removed = _workingChanges.RemoveAll(f => Implementations.JunkFileDetector.PatternFor(f.FilePath) is { } p && set.Contains(p));
        if (removed > 0 && !_workingChanges.Any(f => f.FilePath == ".gitignore"))
        {
            _workingChanges.Add(File(".gitignore", "Added", 64));
        }
        return removed > 0;
    }

    // A picture from the app's own resources (null when there is no WPF application, e.g. in tests).
    private static byte[]? DemoPicture(string name)
    {
        try
        {
            var info = System.Windows.Application.GetResourceStream(
                new Uri($"pack://application:,,,/Ventrail;component/Assets/{name}"));
            if (info is null)
            {
                return null;
            }
            using var stream = info.Stream;
            using var copy = new System.IO.MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        }
        catch (Exception)
        {
            return null;
        }
    }

    public bool HasSavedVersion(string relativePath)
    {
        string path = relativePath.Replace('\\', '/').Trim('/');
        return path.Length > 0 && _filesByCommit.Values.Any(files =>
            files.Any(f => f.FilePath == path || f.FilePath.StartsWith(path + "/")));
    }

    // ---------- helpers ----------

    private void AddCommit(string message, string author, DateTime when, params FileAsset[] files)
    {
        string hash = Guid.NewGuid().ToString("N") + "00000000"; // 40 hex chars, like a SHA-1
        var node = new CommitNode
        {
            Hash = hash,
            Message = message,
            Author = author,
            Timestamp = when,
            ParentHashes = CommitHistory.Count > 0 ? new List<string> { CommitHistory[0].Hash } : new()
        };
        CommitHistory.Insert(0, node); // newest first, same order as the real RepositoryManager
        _filesByCommit[hash] = files.ToList();
    }

    private void SetStaged(string filePath, bool staged)
    {
        var file = _workingChanges.FirstOrDefault(f => f.FilePath == filePath);
        if (file != null)
        {
            file.IsStaged = staged;
        }
    }

    private static FileAsset File(string path, string status, long size)
    {
        return new()
        {
            FilePath = path,
            FileName = System.IO.Path.GetFileName(path),
            TrackStatus = status,
            SizeInBytes = size
        };
    }

    // Hand out copies so the ViewModel can't change the "repository" without calling Stage/Unstage.
    private static FileAsset Clone(FileAsset f)
    {
        return new()
        {
            FilePath = f.FilePath,
            FileName = f.FileName,
            TrackStatus = f.TrackStatus,
            SizeInBytes = f.SizeInBytes,
            IsStaged = f.IsStaged
        };
    }
}

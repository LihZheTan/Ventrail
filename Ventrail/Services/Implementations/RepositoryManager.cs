using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LibGit2Sharp;
using Ventrail.Models;
using Ventrail.Services.Contracts;
using Ventrail.Services.Implementations.Transfer;

namespace Ventrail.Services.Implementations;

/// <summary>
/// Version control core built on LibGit2Sharp.
///
/// Design note: a LibGit2Sharp Repository object holds file handles and is not
/// thread-safe, so every method opens it with "using", does its job and closes it.
/// That means a background thread (Task.Run in the ViewModel) can call any method
/// safely, and the .git folder is never left locked.
///
/// Every operation goes through Use(...), which turns low-level Git and Windows errors into
/// plain-language VentrailExceptions.
/// </summary>
public class RepositoryManager : IRepositoryManager
{
    public string RepoPath { get; private set; } = string.Empty;
    public List<CommitNode> CommitHistory { get; private set; } = new();
    public bool IsRepositoryOpen => !string.IsNullOrEmpty(RepoPath);

    // Written into every NEW repository so temporary and system files never end up in a version.
    // An existing .gitignore is never overwritten.
    internal const string DefaultGitignore =
        "# Created by Ventrail. Files matching these patterns are skipped when saving versions.\n" +
        "# You can edit this file; delete a line to start tracking those files again.\n" +
        "\n" +
        "# Windows / macOS system files\n" +
        "Thumbs.db\n" +
        "ehthumbs.db\n" +
        "desktop.ini\n" +
        "$RECYCLE.BIN/\n" +
        ".DS_Store\n" +
        "\n" +
        "# Office and LibreOffice temporary / lock files (created while a document is open)\n" +
        "~$*\n" +
        "~*.tmp\n" +
        "*.tmp\n" +
        ".~lock.*#\n" +
        "\n" +
        "# Build output and tool folders\n" +
        "bin/\n" +
        "obj/\n" +
        ".vs/\n" +
        "node_modules/\n" +
        "__pycache__/\n";

    static RepositoryManager()
    {
        // Git normally refuses folders owned by another Windows account. That is common for
        // non-technical users (USB/exFAT drives, folders copied from an old PC) and the error
        // is confusing. Ventrail never runs Git hooks or external commands, so the attack this
        // check prevents (running code from a planted repo config) does not apply here.
        GlobalSettings.SetOwnerValidation(false);
    }

    // ---------- opening a folder ----------

    public bool InitRepository(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return false;
        }

        string folder = Path.GetFullPath(path);

        // Discover() walks up from the chosen folder looking for a .git folder, so picking
        // a sub-folder of an existing repository opens that repository instead of
        // accidentally creating a second one nested inside it.
        string? gitDir = Repository.Discover(folder);

        // Not tracked yet: run the equivalent of "git init".
        if (gitDir == null)
        {
            string? reason = WhyFolderIsTooBroad(folder);
            if (reason != null)
            {
                throw new VentrailException(
                    $"Ventrail can't track \"{folder}\" because it is {reason}. " +
                    "Choose a project folder inside it instead (for example a folder in Documents).");
            }

            gitDir = Translate(() => Repository.Init(folder), folder);
            WriteDefaultGitignore(folder);
        }

        string workDir = Translate(() =>
        {
            using var repo = new Repository(gitDir);
            if (repo.Info.IsBare)
            {
                throw new VentrailException(
                    "This folder is a Git storage folder without working files, so there is nothing to track. " +
                    "Choose the folder that contains your documents.");
            }

            return repo.Info.WorkingDirectory;
        }, folder);

        RepoPath = workDir;
        GetCommitHistory();
        return true;
    }

    // ---------- finding and ticking changes ----------

    public List<FileAsset> ScanWorkingDirectory()
    {
        return Use(repo =>
    {
        var options = new StatusOptions
        {
            IncludeUntracked = true,
            RecurseUntrackedDirs = true,   // list files inside new folders, not just the folder
            IncludeIgnored = false
        };

        var result = new List<FileAsset>();
        foreach (StatusEntry entry in repo.RetrieveStatus(options))
        {
            FileStatus s = entry.State;
            if (s == FileStatus.Unaltered || s.HasFlag(FileStatus.Ignored) || IsNestedRepository(entry.FilePath))
            {
                continue;
            }

            result.Add(new FileAsset
            {
                FileName = Path.GetFileName(entry.FilePath),
                FilePath = entry.FilePath,
                SizeInBytes = SafeFileSize(Path.Combine(RepoPath, entry.FilePath)),
                TrackStatus = DescribeStatus(s),
                IsStaged = IsInIndex(s)
            });
        }

        return result.OrderBy(f => f.FilePath).ToList();
    });
    }

    // Git's own commands read a file name as a pattern: in "report[1].docx" the [1] means "the
    // character 1", so staging, restoring or discarding that file also hit "report1.docx".
    // Ventrail therefore never passes names to those commands. It works on the exact path instead.

    public void Stage(string filePath)
    {
        Use(repo =>
    {
        StageExact(repo, filePath);
        repo.Index.Write();
    }, filePath);
    }

    public void StageAll()
    {
        Use(repo =>
    {
        var options = new StatusOptions { IncludeUntracked = true, RecurseUntrackedDirs = true, IncludeIgnored = false };
        foreach (StatusEntry entry in repo.RetrieveStatus(options).ToList())
        {
            if (entry.State == FileStatus.Unaltered || entry.State.HasFlag(FileStatus.Ignored) ||
                IsNestedRepository(entry.FilePath))
            {
                continue;
            }

            StageExact(repo, entry.FilePath);
            // A renamed file is listed under its new name: the old name leaves the next version too.
            if (entry.IndexToWorkDirRenameDetails?.OldFilePath is { } oldPath && oldPath != entry.FilePath)
            {
                StageExact(repo, oldPath);
            }
        }
        repo.Index.Write();
    });
    }

    // Works even before the first commit exists.
    public void Unstage(string filePath)
    {
        Use(repo =>
    {
        // Back to what the last saved version has for this exact path (or nothing, for a new file).
        TreeEntry? saved = repo.Head.Tip?[filePath];
        if (saved?.Target is Blob blob)
        {
            repo.Index.Add(blob, filePath, saved.Mode);
        }
        else if (repo.Index[filePath] != null)
        {
            repo.Index.Remove(filePath);
        }

        repo.Index.Write();
    }, filePath);
    }

    // Stages one exact path: the file as it is on disk, or its removal if it is gone.
    private void StageExact(Repository repo, string filePath)
    {
        if (File.Exists(Path.Combine(RepoPath, filePath)))
        {
            repo.Index.Add(filePath);
        }
        else if (repo.Index[filePath] != null)
        {
            repo.Index.Remove(filePath);
        }
    }

    // A folder inside this one that has its own Git history (for example a project downloaded from
    // GitHub) is listed by Git as "folder/". Git can't save its files into this history, so
    // Ventrail leaves it alone instead of failing.
    private static bool IsNestedRepository(string statusPath)
    {
        return statusPath.EndsWith('/');
    }

    // Writes one file exactly as it is in a saved version, and stages it (like
    // "git checkout <version> -- file", but for the exact path only).
    private void WriteFromCommit(Repository repo, Commit commit, string filePath)
    {
        if (commit[filePath]?.Target is not Blob blob)
        {
            throw new VentrailException($"\"{filePath}\" is not part of that version.");
        }

        string full = Path.Combine(RepoPath, filePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        if (File.Exists(full) && File.GetAttributes(full).HasFlag(FileAttributes.ReadOnly))
        {
            File.SetAttributes(full, FileAttributes.Normal);
        }

        using (Stream content = blob.GetContentStream(new FilteringOptions(filePath)))
        using (var file = new FileStream(full, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            content.CopyTo(file);
        }

        repo.Index.Add(filePath);
    }

    // ---------- saving versions and reading the history ----------

    public bool Commit(string message, string author)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return false;
        }

        bool committed = Use(repo =>
        {
            // Nothing staged -> nothing to commit. Check first instead of relying on the exception.
            bool hasStaged = repo.RetrieveStatus().Any(e => IsInIndex(e.State));
            if (!hasStaged)
            {
                return false;
            }

            Signature signature = BuildSignature(repo, author);
            try
            {
                // LibGit2Sharp hashes the staged tree, links it to HEAD as its parent,
                // writes the commit object and moves the branch pointer forward.
                repo.Commit(message.Trim(), signature, signature);
            }
            catch (EmptyCommitException)
            {
                return false;
            }
            return true;
        });

        if (committed)
        {
            GetCommitHistory();
        }

        return committed;
    }

    public List<CommitNode> GetCommitHistory()
    {
        CommitHistory = Use(repo =>
        {
            // Brand-new repository: HEAD points at a branch with no commits yet.
            if (repo.Head.Tip == null)
            {
                return new List<CommitNode>();
            }

            var filter = new CommitFilter
            {
                IncludeReachableFrom = repo.Head,
                SortBy = CommitSortStrategies.Topological | CommitSortStrategies.Time
            };

            return repo.Commits.QueryBy(filter)
                .Take(500) // cap so huge histories don't freeze the UI; add paging later if needed
                .Select(c => new CommitNode
                {
                    Hash = c.Sha,
                    Message = c.MessageShort,
                    Description = Body(c.Message),
                    Author = c.Author.Name,
                    Timestamp = c.Author.When.LocalDateTime,
                    ParentHashes = c.Parents.Select(p => p.Sha).ToList()
                })
                .ToList();
        });
        return CommitHistory;
    }

    // Everything after the first line of a commit message (the optional description).
    private static string Body(string message)
    {
        int newline = message.IndexOf('\n');
        return newline < 0 ? string.Empty : message[(newline + 1)..].Trim();
    }

    public string GetCurrentBranchName()
    {
        if (!IsRepositoryOpen)
        {
            return string.Empty;
        }

        return Use(repo => repo.Head.FriendlyName);   // "master" or "main" depending on the user's Git config
    }

    public List<FileAsset> GetFilesInCommit(string commitHash)
    {
        return Use(repo =>
    {
        Commit commit = repo.Lookup<Commit>(commitHash)
            ?? throw new VentrailException($"Version {commitHash[..Math.Min(7, commitHash.Length)]} was not found.");

        // Compare this snapshot with its parent (null parent = first commit, everything is new).
        Tree? parentTree = commit.Parents.FirstOrDefault()?.Tree;
        using TreeChanges changes = repo.Diff.Compare<TreeChanges>(parentTree, commit.Tree);

        return changes
            .Where(c => c.Status != ChangeKind.Deleted)   // a deleted file can't be restored from this version
            .Select(c => new FileAsset
            {
                FileName = Path.GetFileName(c.Path),
                FilePath = c.Path,
                TrackStatus = c.Status == ChangeKind.Added ? "Added" : c.Status.ToString(),
                SizeInBytes = (commit[c.Path]?.Target as Blob)?.Size ?? 0,
                IsStaged = false
            })
            .OrderBy(f => f.FilePath)
            .ToList();
    });
    }

    public void RestoreFileFromCommit(string filePath, string commitHash)
    {
        Use(repo =>
    {
        // Same as "git checkout <commit> -- <file>": the old version replaces the file
        // on disk and is staged. Nothing in history is lost, and the user can still undo.
        Commit commit = repo.Lookup<Commit>(commitHash)
            ?? throw new VentrailException($"Version {commitHash[..Math.Min(7, commitHash.Length)]} was not found.");
        WriteFromCommit(repo, commit, filePath);
        repo.Index.Write();

        // Make sure the file on disk really matches the old version, so the user is never told
        // "Restored" when nothing changed.
        if (commit[filePath]?.Target is Blob blob &&
            !FileMatchesBlob(Path.Combine(RepoPath, filePath), blob, filePath))
        {
            throw new VentrailException(
                $"\"{filePath}\" could not be replaced. If it is open in another program, close it and try again.");
        }
    }, filePath);
    }

    // ---------- discarding changes and comparing files ----------

    public string? DiscardChanges(string filePath)
    {
        return Use(repo =>
    {
        StatusEntry entry = repo.RetrieveStatus(new StatusOptions { IncludeUntracked = true, RecurseUntrackedDirs = true })
            .FirstOrDefault(e => e.FilePath == filePath)
            ?? throw new VentrailException($"\"{filePath}\" has no unsaved changes to discard.");

        // A rename shows up under the new name; discarding it also brings back the old name.
        string? oldPath = entry.HeadToIndexRenameDetails?.OldFilePath
                       ?? entry.IndexToWorkDirRenameDetails?.OldFilePath;
        Commit? head = repo.Head.Tip;

        // 1. Safety copy: move the current file to the Recycle Bin (or backup folder) first.
        string full = Path.Combine(RepoPath, filePath);
        string? movedTo = File.Exists(full) ? SafeDelete.MoveAway(full, filePath) : null;

        // 2. Files that were never saved are simply taken out of the staging area.
        if (head?[filePath] == null)
        {
            if (repo.Index[filePath] != null)
            {
                repo.Index.Remove(filePath);
            }
        }

        // 3. Files that have a saved version get it back, like "git checkout HEAD -- file".
        foreach (string path in new[] { filePath, oldPath }.Where(p => p != null && head?[p] != null).Select(p => p!).Distinct())
        {
            WriteFromCommit(repo, head!, path);
        }

        repo.Index.Write();

        return movedTo;
    }, filePath);
    }

    // Bigger files are not compared line by line (too slow, and too long to read anyway).
    private const long MaxDiffBytes = 2 * 1024 * 1024;
    private const int MaxDiffLines = 3000;
    private const long MaxNotebookBytes = 25 * 1024 * 1024;   // also the limit for Word, Excel, PowerPoint, CSV and PDF files
    private const long MaxPictureBytes = 15 * 1024 * 1024;

    // Picture types WPF can show (WebP when Windows has its codec).
    private static readonly string[] PictureExtensions = { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".tif", ".tiff", ".ico", ".webp" };

    public static bool IsPicture(string filePath) =>
        PictureExtensions.Contains(Path.GetExtension(filePath).ToLowerInvariant());

    private static byte[] ReadBlob(Blob blob)
    {
        using var stream = blob.GetContentStream();
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    // Null if the file can't be read right now (for example another program has it locked).
    private static byte[]? TryReadAllBytes(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var copy = new MemoryStream();
            fs.CopyTo(copy);
            return copy.ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public FileDiff GetFileDiff(string filePath)
    {
        return Use(repo =>
    {
        var diff = new FileDiff { FilePath = filePath };
        string full = Path.Combine(RepoPath, filePath);
        Blob? saved = repo.Head.Tip?[filePath]?.Target as Blob;
        bool onDisk = File.Exists(full);
        long size = Math.Max(onDisk ? SafeFileSize(full) : 0, saved?.Size ?? 0);

        // Jupyter notebooks are compared cell by cell, without their outputs. They get a higher size
        // limit because most of a notebook's size is embedded results (charts), which are skipped.
        if (NotebookReader.IsNotebook(filePath) && size <= MaxNotebookBytes && (saved != null || onDisk))
        {
            FileDiff? notebook = NotebookDiff.Build(filePath,
                saved?.GetContentText(), onDisk ? File.ReadAllText(full) : null, MaxDiffLines);
            if (notebook != null)
            {
                return notebook;
            }
            // Not a readable notebook (for example half-written): compare it as plain text below.
        }

        // Pictures: the saved copy and the new one, side by side.
        if (IsPicture(filePath) && (saved != null || onDisk))
        {
            if (size > MaxPictureBytes)
            {
                diff.Message = "This picture is too large to preview. You can still undo the changes to the whole file.";
                return diff;
            }
            diff.OldImage = saved is null ? null : ReadBlob(saved);
            diff.NewImage = onDisk ? TryReadAllBytes(full) : null;
            if (diff.IsPicture)
            {
                diff.Message = "The saved picture and the new one, side by side.";
                return diff;
            }
        }

        // Word, Excel, PowerPoint, CSV and PDF files: by their contents.
        if (DocumentDiff.IsDocument(filePath) && size <= MaxNotebookBytes && (saved != null || onDisk))
        {
            byte[]? now = onDisk ? TryReadAllBytes(full) : null;
            if (!onDisk || now != null)
            {
                FileDiff? document = DocumentDiff.Build(filePath, saved is null ? null : ReadBlob(saved), now, MaxDiffLines);
                if (document != null)
                {
                    return document;
                }
            }
        }

        if (size > MaxDiffBytes)
        {
            diff.Message = "This file is too large to compare line by line. You can still undo the changes to the whole file.";
            return diff;
        }
        if (saved?.IsBinary == true || (onDisk && LooksBinary(full)))
        {
            diff.Message = WhyNotCompared(filePath) + "You can still undo the changes to the whole file.";
            return diff;
        }

        if (saved == null && !onDisk)
        {
            // Ticked as a new file, then deleted from the folder before it was ever saved.
            diff.Message = "This file was added and then removed from the folder again, so there is nothing to compare.";
            return diff;
        }

        if (saved == null || !onDisk)
        {
            // New file: every line is added. Deleted file: every line is removed.
            string text = onDisk ? File.ReadAllText(full) : saved!.GetContentText(new FilteringOptions(filePath));
            AddWholeFile(diff, text, onDisk ? DiffLineKind.Added : DiffLineKind.Removed);
        }
        else
        {
            // Changed file: last saved version (HEAD) against the file on disk, 3 lines of context.
            Patch patch = repo.Diff.Compare<Patch>(repo.Head.Tip!.Tree, DiffTargets.WorkingDirectory,
                new[] { filePath }, null, new CompareOptions { ContextLines = 3 });
            PatchEntryChanges? entry = patch[filePath];
            if (entry?.IsBinaryComparison == true)
            {
                diff.Message = "This file can't be compared line by line.";
                return diff;
            }
            diff.IsTruncated = ParsePatch(entry?.Patch ?? string.Empty, diff.Lines);
            diff.ContentBefore = saved.Size;
            diff.ContentAfter = SafeFileSize(full);
            if (Path.GetExtension(filePath).ToLowerInvariant() is ".md" or ".markdown")
            {
                ChangedParts.Fill(diff, ChangedParts.ReadMarkdown(saved.GetContentText()), ChangedParts.ReadMarkdown(File.ReadAllText(full)));
            }
        }

        diff.LinesAdded = diff.Lines.Count(l => l.Kind == DiffLineKind.Added);
        diff.LinesRemoved = diff.Lines.Count(l => l.Kind == DiffLineKind.Removed);
        if (diff.Lines.Count == 0)
        {
            diff.Message = saved == null ? "This new file is empty."
                         : !onDisk ? "The deleted file was empty."
                         : "No text changes (only the file's details, such as line endings, changed).";
        }

        return diff;
    }, filePath);
    }

    public FileDiff GetFileDiffInCommit(string filePath, string commitHash)
    {
        return Use(repo =>
    {
        Commit commit = repo.Lookup<Commit>(commitHash)
            ?? throw new VentrailException($"Version {commitHash[..Math.Min(7, commitHash.Length)]} was not found.");

        // What this version did to the file, compared with the version before it. Uses the same
        // comparison as GetFilesInCommit, so a renamed file is compared with its old name.
        Tree? parentTree = commit.Parents.FirstOrDefault()?.Tree;
        using TreeChanges changes = repo.Diff.Compare<TreeChanges>(parentTree, commit.Tree);
        TreeEntryChanges? change = changes.FirstOrDefault(c => c.Path == filePath);
        string oldPath = change?.OldPath is { Length: > 0 } p ? p : filePath;

        Blob? before = parentTree?[oldPath]?.Target as Blob;
        Blob? after = commit[filePath]?.Target as Blob;
        var diff = new FileDiff { FilePath = filePath };

        if (before == null && after == null)
        {
            diff.Message = $"\"{filePath}\" is not part of this version.";
            return diff;
        }
        if (change == null)
        {
            diff.Message = "This version did not change this file.";
            return diff;
        }

        long size = Math.Max(before?.Size ?? 0, after?.Size ?? 0);
        if (NotebookReader.IsNotebook(filePath) && size <= MaxNotebookBytes)
        {
            FileDiff? notebook = NotebookDiff.Build(filePath,
                before?.GetContentText(), after?.GetContentText(), MaxDiffLines);
            if (notebook != null)
            {
                return notebook;
            }
        }

        if (IsPicture(filePath))
        {
            if (size > MaxPictureBytes)
            {
                diff.Message = "This picture is too large to preview. You can still restore the whole file.";
                return diff;
            }
            diff.OldImage = before is null ? null : ReadBlob(before);
            diff.NewImage = after is null ? null : ReadBlob(after);
            diff.Message = "The picture before and after this version, side by side.";
            return diff;
        }

        if (DocumentDiff.IsDocument(filePath) && size <= MaxNotebookBytes)
        {
            FileDiff? document = DocumentDiff.Build(filePath, before is null ? null : ReadBlob(before),
                                                    after is null ? null : ReadBlob(after), MaxDiffLines);
            if (document != null)
            {
                if (oldPath != filePath)
                {
                    document.Note = $"Renamed from {oldPath} · {document.Note}";
                }
                return document;
            }
        }

        if (size > MaxDiffBytes)
        {
            diff.Message = "This file is too large to compare line by line. You can still restore the whole file.";
            return diff;
        }
        if (before?.IsBinary == true || after?.IsBinary == true)
        {
            diff.Message = WhyNotCompared(filePath) + "You can still restore the whole file.";
            return diff;
        }

        if (before == null || after == null)
        {
            // Added in this version: every line is new. Deleted in this version: every line is gone.
            bool added = before == null;
            Blob blob = (added ? after : before)!;
            AddWholeFile(diff, blob.GetContentText(new FilteringOptions(added ? filePath : oldPath)),
                added ? DiffLineKind.Added : DiffLineKind.Removed);
        }
        else
        {
            ContentChanges content = repo.Diff.Compare(before, after, new CompareOptions { ContextLines = 3 });
            if (content.IsBinaryComparison)
            {
                diff.Message = "This file can't be compared line by line.";
                return diff;
            }
            diff.IsTruncated = ParsePatch(content.Patch ?? string.Empty, diff.Lines);
        }

        diff.LinesAdded = diff.Lines.Count(l => l.Kind == DiffLineKind.Added);
        diff.LinesRemoved = diff.Lines.Count(l => l.Kind == DiffLineKind.Removed);
        if (oldPath != filePath)
        {
            diff.Note = $"Renamed from {oldPath}";
        }
        if (diff.Lines.Count == 0)
        {
            diff.Message = oldPath != filePath ? $"Renamed from {oldPath}, with no text changes."
                         : before == null ? "This file was added empty."
                         : after == null ? "The deleted file was empty."
                         : "No text changes (only the file's details, such as line endings, changed).";
        }

        return diff;
    }, filePath);
    }

    public bool IgnorePatterns(IEnumerable<string> patterns)
    {
        if (!IsRepositoryOpen)
        {
            throw new VentrailException("Open a folder first.");
        }
        return JunkFileDetector.WriteGitignore(RepoPath, patterns);
    }

    public bool HasSavedVersion(string relativePath)
    {
        string path = relativePath.Replace('\\', '/').Trim('/');
        return path.Length > 0 && Use(repo => repo.Head.Tip?[path] != null);
    }

    // Documents only get here when they couldn't be opened as their type.
    private static string WhyNotCompared(string filePath) => DocumentDiff.KindOf(filePath) is { } kind
        ? $"This {kind} couldn't be read, so it can't be compared. It may be damaged or protected by a password. "
        : "This kind of file (for example a video, a zip file or an older Office file) can't be compared line by line. ";

    // Every line of a new or deleted file, as added or removed lines.
    private static void AddWholeFile(FileDiff diff, string text, DiffLineKind kind)
    {
        int n = 0;
        foreach (string line in SplitLines(text))
        {
            if (++n > MaxDiffLines)
            {
                diff.IsTruncated = true;
                break;
            }
            diff.Lines.Add(new DiffLine
            {
                Kind = kind,
                Text = line,
                NewLineNumber = kind == DiffLineKind.Added ? n : null,
                OldLineNumber = kind == DiffLineKind.Removed ? n : null
            });
        }
    }

    // Turns unified-diff text ("@@ -3,4 +3,5 @@", "+added", "-removed", " same") into DiffLines.
    // Returns true if it stopped early because of MaxDiffLines.
    internal static bool ParsePatch(string patch, List<DiffLine> lines)
    {
        int oldNo = 0, newNo = 0;
        bool inHunk = false;
        foreach (string raw in SplitLines(patch))
        {
            if (lines.Count >= MaxDiffLines)
            {
                return true;
            }

            if (raw.StartsWith("@@"))
            {
                // @@ -oldStart[,count] +newStart[,count] @@ optional section text
                var parts = raw.Split(' ');
                oldNo = int.Parse(parts[1].TrimStart('-').Split(',')[0]);
                newNo = int.Parse(parts[2].TrimStart('+').Split(',')[0]);
                inHunk = true;
                lines.Add(new DiffLine { Kind = DiffLineKind.Hunk, Text = $"Around line {newNo}" });
                continue;
            }
            if (!inHunk || raw.StartsWith("\\"))
            {
                continue;   // file header lines / "\ No newline at end of file"
            }

            if (raw.StartsWith("+"))
            {
                lines.Add(new DiffLine { Kind = DiffLineKind.Added, Text = raw[1..], NewLineNumber = newNo++ });
            }
            else if (raw.StartsWith("-"))
            {
                lines.Add(new DiffLine { Kind = DiffLineKind.Removed, Text = raw[1..], OldLineNumber = oldNo++ });
            }
            else
            {
                lines.Add(new DiffLine
                {
                    Kind = DiffLineKind.Context,
                    Text = raw.Length > 0 ? raw[1..] : string.Empty,
                    OldLineNumber = oldNo++,
                    NewLineNumber = newNo++
                });
            }
        }
        return false;
    }

    private static IEnumerable<string> SplitLines(string text)
    {
        if (text.Length == 0)
        {
            yield break;
        }

        var lines = text.Replace("\r\n", "\n").Split('\n');
        int count = text.EndsWith('\n') ? lines.Length - 1 : lines.Length;   // no empty line after the last newline
        for (int i = 0; i < count; i++)
        {
            yield return lines[i];
        }
    }

    // Same rule Git uses: a zero byte in the first 8000 bytes means "binary".
    private static bool LooksBinary(string fullPath)
    {
        using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var buffer = new byte[8000];
        int n = fs.Read(buffer, 0, buffer.Length);
        return Array.IndexOf(buffer, (byte)0, 0, n) >= 0;
    }

    // ---------- receiving versions from another computer ----------

    /// <summary>
    /// Adds the versions in a verified package to this repository. The files on disk only change
    /// when that is completely safe: the other computer's version must simply continue this one
    /// (a fast-forward) and there must be no unsaved changes here. Otherwise the received version
    /// is kept beside the local one (refs/remotes/&lt;computer&gt;/&lt;branch&gt;) and nothing is overwritten.
    /// </summary>
    public ImportResult ImportVersionPackage(string packageFile, string headHash, string branch, string sourceName)
    {
        return Use(repo =>
        {
            VersionPackage.Unpack(packageFile, repo.Info.Path);
            var remote = VerifyReceivedHistory(repo, headHash);
            string savedAs = $"refs/remotes/{SafeRefPart(sourceName)}/{SafeRefPart(branch)}";
            repo.Refs.Add(savedAs, remote.Id, allowOverwrite: true);

            var local = repo.Head.Tip;
            bool dirty = repo.RetrieveStatus(new StatusOptions { IncludeUntracked = true }).IsDirty;
            if (local is null)   // nothing saved here yet: take the received history as it is
            {
                if (dirty)
                {
                    return new ImportResult(ImportOutcome.WaitingForSave, remote.Sha, savedAs);
                }

                repo.Refs.Add(repo.Refs.Head.TargetIdentifier, remote.Id, allowOverwrite: true);
                repo.Reset(ResetMode.Hard, remote);
                return new ImportResult(ImportOutcome.Updated, remote.Sha, savedAs);
            }
            if (local.Sha == remote.Sha)
            {
                return new ImportResult(ImportOutcome.AlreadyUpToDate, remote.Sha, savedAs);
            }

            var mergeBase = repo.ObjectDatabase.FindMergeBase(local, remote);
            if (mergeBase?.Sha == remote.Sha)
            {
                return new ImportResult(ImportOutcome.AlreadyNewer, remote.Sha, savedAs);
            }

            if (mergeBase?.Sha != local.Sha)
            {
                return new ImportResult(ImportOutcome.Diverged, remote.Sha, savedAs);
            }

            if (dirty)
            {
                return new ImportResult(ImportOutcome.WaitingForSave, remote.Sha, savedAs);
            }

            repo.Reset(ResetMode.Hard, remote);   // fast-forward: the working folder was clean
            return new ImportResult(ImportOutcome.Updated, remote.Sha, savedAs);
        });
    }

    /// <summary>Creates a new repository in an empty (or new) folder from a verified package and opens it.</summary>
    public bool InitFromPackage(string folder, string packageFile, string headHash, string branch)
    {
        folder = Path.GetFullPath(folder);
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
        {
            throw new VentrailException($"\"{folder}\" is not empty. Choose an empty folder for the copy.");
        }

        Directory.CreateDirectory(folder);

        Translate(() =>
        {
            Repository.Init(folder);
            using var repo = new Repository(folder);
            VersionPackage.Unpack(packageFile, repo.Info.Path);
            var remote = VerifyReceivedHistory(repo, headHash);
            string branchRef = "refs/heads/" + SafeRefPart(branch);
            repo.Refs.Add(branchRef, remote.Id, allowOverwrite: true);
            repo.Refs.UpdateTarget(repo.Refs.Head, branchRef);
            repo.Reset(ResetMode.Hard, remote);
            return true;
        }, folder);

        RepoPath = folder;
        GetCommitHistory();
        return true;
    }

    // Git names every object by the hash of its content and checks that hash when it reads it, so
    // reading every version and folder listing proves the received history is complete and intact.
    private static Commit VerifyReceivedHistory(Repository repo, string headHash)
    {
        try
        {
            var head = repo.Lookup<Commit>(headHash)
                       ?? throw new VentrailException("The received versions are incomplete, so nothing was changed.");
            var seenTrees = new HashSet<ObjectId>();
            void Walk(Tree tree)
            {
                if (!seenTrees.Add(tree.Id))
                {
                    return;
                }

                foreach (var entry in tree)
                {
                    if (entry.TargetType == TreeEntryTargetType.Tree)
                    {
                        Walk((Tree)entry.Target);
                    }
                    else if (entry.TargetType == TreeEntryTargetType.Blob && repo.ObjectDatabase.RetrieveObjectMetadata(entry.Target.Id) is null)
                    {
                        throw new VentrailException("A file in the received versions is missing, so nothing was changed.");
                    }
                }
            }
            foreach (var c in repo.Commits.QueryBy(new CommitFilter { IncludeReachableFrom = head }))
            {
                Walk(c.Tree);
            }

            return head;
        }
        catch (LibGit2SharpException ex)
        {
            throw new VentrailException("The received versions failed Git's own check, so nothing was changed.", ex);
        }
    }

    // A computer or branch name as one safe part of a Git reference name.
    private static string SafeRefPart(string name)
    {
        string clean = System.Text.RegularExpressions.Regex.Replace(name ?? "", "[^A-Za-z0-9_-]", "-").Trim('-');
        return clean.Length == 0 ? "peer" : clean;
    }

    // ---------- error handling ----------

    // Opens the repository for one operation and translates errors into plain language.
    // One operation at a time: two at once (for example ticking two files quickly) would fight over
    // Git's index lock and one of them would fail with "another program is using...".
    private readonly object _gate = new();

    private T Use<T>(Func<Repository, T> work, string? filePath = null)
    {
        EnsureOpen();
        lock (_gate)
        {
            return Translate(() =>
            {
                using var repo = new Repository(RepoPath);
                return work(repo);
            }, RepoPath, filePath);
        }
    }

    private void Use(Action<Repository> work, string? filePath = null)
    {
        Use(repo => { work(repo); return true; }, filePath);
    }

    private static T Translate<T>(Func<T> work, string folder, string? filePath = null)
    {
        string what = filePath != null ? $"\"{filePath}\"" : "a file in this folder";
        try
        {
            return work();
        }
        catch (VentrailException)
        {
            throw;
        }
        catch (RepositoryNotFoundException ex)
        {
            throw new VentrailException(
                $"\"{folder}\" can't be found any more. It may have been moved, renamed or deleted, " +
                "or it is on a drive that isn't connected.", ex);
        }
        catch (LockedFileException ex)
        {
            throw new VentrailException(
                "Another program is using the version history of this folder (or an earlier save was " +
                "interrupted). Close other Git tools, wait a moment and try again.", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new VentrailException(
                $"Windows didn't allow Ventrail to access {what}. Check that you have permission " +
                "to change this folder, then try again.", ex);
        }
        catch (Exception ex) when (ex is LibGit2SharpException or IOException && IsAccessProblem(ex.Message))
        {
            throw new VentrailException(
                $"Ventrail couldn't read or write {what}. If it is open in another program " +
                "(Word, Excel, Photoshop...), close it and try again. If a sub-folder is protected, " +
                "add it to the .gitignore file so it is skipped.", ex);
        }
    }

    private static bool IsAccessProblem(string message)
    {
        return message.Contains("denied", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("permission", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("being used by another process", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("could not open", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("failed to open", StringComparison.OrdinalIgnoreCase);
    }

    private void EnsureOpen()
    {
        if (!IsRepositoryOpen)
        {
            throw new VentrailException("No folder is open. Select a folder first.");
        }
    }

    // ---------- helpers for opening a folder ----------

    // Tracking a whole drive, Windows or the user's profile would scan (and copy into history)
    // hundreds of thousands of files, so Ventrail refuses to create a repository there.
    internal static string? WhyFolderIsTooBroad(string folder)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string? root = Path.GetPathRoot(full);
        if (root != null && string.Equals(Path.TrimEndingDirectorySeparator(root), full, StringComparison.OrdinalIgnoreCase))
        {
            return "a whole drive";
        }

        var broad = new (Environment.SpecialFolder Folder, string Reason)[]
        {
            (Environment.SpecialFolder.Windows, "the Windows system folder"),
            (Environment.SpecialFolder.ProgramFiles, "the Program Files folder"),
            (Environment.SpecialFolder.ProgramFilesX86, "the Program Files folder"),
            (Environment.SpecialFolder.UserProfile, "your whole user folder"),
            (Environment.SpecialFolder.ApplicationData, "a hidden app settings folder"),
            (Environment.SpecialFolder.LocalApplicationData, "a hidden app settings folder"),
        };
        foreach (var (special, reason) in broad)
        {
            string path = Environment.GetFolderPath(special);
            if (!string.IsNullOrEmpty(path) &&
                string.Equals(Path.TrimEndingDirectorySeparator(path), full, StringComparison.OrdinalIgnoreCase))
            {
                return reason;
            }
        }
        return null;
    }

    private static void WriteDefaultGitignore(string folder)
    {
        string path = Path.Combine(folder, ".gitignore");
        if (File.Exists(path))
        {
            return;
        }

        try
        {
            File.WriteAllText(path, DefaultGitignore);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not fatal: the repository works without it, temporary files just show up as changes.
        }
    }

    // ---------- helpers ----------

    // A file can disappear or be locked between the scan and reading its size; never fail the scan for that.
    private static long SafeFileSize(string fullPath)
    {
        try
        {
            return File.Exists(fullPath) ? new FileInfo(fullPath).Length : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    // Compares the file on disk with a stored version, after line-ending filters (what checkout writes).
    private static bool FileMatchesBlob(string fullPath, Blob blob, string filePath)
    {
        if (!File.Exists(fullPath))
        {
            return false;
        }

        using var expected = blob.GetContentStream(new FilteringOptions(filePath));
        using var actual = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var a = new byte[81920];
        var b = new byte[81920];
        while (true)
        {
            int na = expected.ReadAtLeast(a, a.Length, throwOnEndOfStream: false);
            int nb = actual.ReadAtLeast(b, b.Length, throwOnEndOfStream: false);
            if (na != nb || !a.AsSpan(0, na).SequenceEqual(b.AsSpan(0, nb)))
            {
                return false;
            }

            if (na == 0)
            {
                return true;
            }
        }
    }

    private static bool IsInIndex(FileStatus s)
    {
        return s.HasFlag(FileStatus.NewInIndex) ||
        s.HasFlag(FileStatus.ModifiedInIndex) ||
        s.HasFlag(FileStatus.DeletedFromIndex) ||
        s.HasFlag(FileStatus.RenamedInIndex) ||
        s.HasFlag(FileStatus.TypeChangeInIndex);
    }

    // Plain-language labels for the UI (no "index", "workdir" jargon).
    private static string DescribeStatus(FileStatus s)
    {
        if (s.HasFlag(FileStatus.Conflicted))
        {
            return "Conflict";
        }

        if (s.HasFlag(FileStatus.NewInWorkdir) || s.HasFlag(FileStatus.NewInIndex))
        {
            return "Added";
        }

        if (s.HasFlag(FileStatus.DeletedFromWorkdir) || s.HasFlag(FileStatus.DeletedFromIndex))
        {
            return "Deleted";
        }

        if (s.HasFlag(FileStatus.RenamedInWorkdir) || s.HasFlag(FileStatus.RenamedInIndex))
        {
            return "Renamed";
        }

        return "Modified";
    }

    private static Signature BuildSignature(Repository repo, string author)
    {
        // Prefer the user's global Git identity if they have one configured.
        Signature? configured = repo.Config.BuildSignature(DateTimeOffset.Now);
        string name = !string.IsNullOrWhiteSpace(author) ? author.Trim()
                    : configured?.Name ?? Environment.UserName;
        string email = configured?.Email ?? $"{Environment.UserName}@ventrail.local";
        return new Signature(name, email, DateTimeOffset.Now);
    }
}

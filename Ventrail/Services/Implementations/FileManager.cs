using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Ventrail.Services.Contracts;

namespace Ventrail.Services.Implementations;

/// <summary>
/// File management on the Files page: new folder, rename, move and delete inside the open repository.
/// Paths are relative to the repository folder ("notes/todo.md", "" = the top level) and always
/// stay inside it; Git's own ".git" folder can never be touched. Deleting never destroys anything:
/// the file or folder goes to the Recycle Bin (or a backup folder, see SafeDelete).
/// Errors are VentrailExceptions with a message that can be shown as it is.
/// </summary>
public static class FileManager
{
    private static readonly string[] ReservedNames =
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    /// <summary>Creates a folder inside parentFolder; returns its relative path.</summary>
    public static string CreateFolder(string root, string parentFolder, string name)
    {
        name = CheckName(name);
        string parent = FullPath(root, parentFolder);
        if (!Directory.Exists(parent))
        {
            throw new VentrailException($"The folder \"{Display(parentFolder)}\" no longer exists. Scan again and retry.");
        }
        string full = Path.Combine(parent, name);
        EnsureFree(full, name);
        Directory.CreateDirectory(full);
        return Relative(root, full);
    }

    /// <summary>Gives a file or folder a new name in the same place; returns its new relative path.</summary>
    public static string Rename(string root, string path, string newName)
    {
        newName = CheckName(newName);
        string full = ExistingPath(root, path);
        string target = Path.Combine(Path.GetDirectoryName(full)!, newName);
        if (string.Equals(full, target, StringComparison.Ordinal))
        {
            return Relative(root, full);   // same name: nothing to do
        }
        // Only the capital letters change ("notes" -> "Notes"): Windows sees the same name, so it's allowed.
        bool sameIgnoringCase = string.Equals(full, target, StringComparison.OrdinalIgnoreCase);
        if (!sameIgnoringCase)
        {
            EnsureFree(target, newName);
            MoveOnDisk(full, target, path);
        }
        else
        {
            // Windows treats "notes" and "Notes" as the same name, so go through a temporary one.
            string temp = full + ".ventrail-rename-" + Guid.NewGuid().ToString("N")[..6];
            MoveOnDisk(full, temp, path);
            MoveOnDisk(temp, target, path);
        }
        return Relative(root, target);
    }

    /// <summary>Moves a file or folder into targetFolder ("" = the top level); returns its new relative path.</summary>
    public static string Move(string root, string path, string targetFolder)
    {
        string full = ExistingPath(root, path);
        string folder = FullPath(root, targetFolder);
        if (!Directory.Exists(folder))
        {
            throw new VentrailException($"The folder \"{Display(targetFolder)}\" no longer exists. Scan again and retry.");
        }
        if (Directory.Exists(full) && IsSameOrInside(folder, full))
        {
            throw new VentrailException("A folder can't be moved into itself or into one of its own folders.");
        }
        string target = Path.Combine(folder, Path.GetFileName(full));
        if (string.Equals(Path.GetDirectoryName(full), folder, StringComparison.OrdinalIgnoreCase))
        {
            throw new VentrailException($"\"{Path.GetFileName(full)}\" is already in \"{Display(targetFolder)}\".");
        }
        EnsureFree(target, Path.GetFileName(full));
        MoveOnDisk(full, target, path);
        return Relative(root, target);
    }

    /// <summary>Sends a file or folder to the Recycle Bin (or a backup folder); returns where it went.</summary>
    public static string Delete(string root, string path)
    {
        string full = ExistingPath(root, path);
        try
        {
            return Directory.Exists(full)
                ? SafeDelete.MoveAwayFolder(full, Relative(root, full))
                : SafeDelete.MoveAway(full, Relative(root, full));
        }
        catch (IOException)
        {
            throw InUse(path);
        }
        catch (UnauthorizedAccessException)
        {
            throw InUse(path);
        }
    }

    /// <summary>Every folder in the repository (".git" left out), for "Move to...". Capped so huge trees stay quick.</summary>
    public static List<string> ListFolders(string root, int max = 1000)
    {
        var result = new List<string>();
        var pending = new Queue<string>();
        pending.Enqueue(root);
        while (pending.Count > 0 && result.Count < max)
        {
            string dir = pending.Dequeue();
            IEnumerable<string> subs;
            try
            {
                subs = Directory.EnumerateDirectories(dir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;   // a folder we may not read is skipped
            }
            foreach (string sub in subs)
            {
                if (Path.GetFileName(sub).Equals(".git", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                result.Add(Relative(root, sub));
                pending.Enqueue(sub);
            }
        }
        return result.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).Take(max).ToList();
    }

    /// <summary>A plain-language reason why a name can't be used, or null if it is fine.</summary>
    public static string? ProblemWithName(string? name)
    {
        string n = (name ?? string.Empty).Trim();
        if (n.Length == 0)
        {
            return "Please type a name.";
        }
        if (n is "." or "..")
        {
            return "\".\" and \"..\" can't be used as names.";
        }
        if (n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || n.Contains('/') || n.Contains('\\'))
        {
            return "A name can't contain any of these characters: \\ / : * ? \" < > |";
        }
        if (n.EndsWith('.'))
        {
            return "Windows doesn't allow a name that ends with a dot.";
        }
        if (n.Equals(".git", StringComparison.OrdinalIgnoreCase))
        {
            return "\".git\" is the name of Git's own folder, so it can't be used.";
        }
        string stem = n.Split('.')[0];
        if (ReservedNames.Contains(stem, StringComparer.OrdinalIgnoreCase))
        {
            return $"\"{stem}\" is a name Windows keeps for itself. Please choose another.";
        }
        if (n.Length > 200)
        {
            return "That name is too long (200 characters at most).";
        }
        return null;
    }

    // ---------- helpers ----------

    private static string CheckName(string name)
    {
        string? problem = ProblemWithName(name);
        if (problem != null)
        {
            throw new VentrailException(problem);
        }
        return name.Trim();
    }

    // Full path of a relative path, refusing anything outside the repository or inside .git.
    private static string FullPath(string root, string relative)
    {
        string rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        string rel = (relative ?? string.Empty).Replace('/', Path.DirectorySeparatorChar).Trim(Path.DirectorySeparatorChar);
        string full = Path.GetFullPath(rel.Length == 0 ? rootFull : Path.Combine(rootFull, rel)).TrimEnd(Path.DirectorySeparatorChar);
        if (!IsSameOrInside(full, rootFull))
        {
            throw new VentrailException("Ventrail only manages files inside the open repository folder.");
        }
        string inside = Path.GetRelativePath(rootFull, full);
        if (inside.Split(Path.DirectorySeparatorChar)[0].Equals(".git", StringComparison.OrdinalIgnoreCase))
        {
            throw new VentrailException("Git's own \".git\" folder holds your saved versions, so Ventrail never changes it by hand.");
        }
        return full;
    }

    private static string ExistingPath(string root, string relative)
    {
        string full = FullPath(root, relative);
        if (string.Equals(full, Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
        {
            throw new VentrailException("The repository folder itself can't be renamed, moved or deleted from here.");
        }
        if (!File.Exists(full) && !Directory.Exists(full))
        {
            throw new VentrailException($"\"{Display(relative)}\" no longer exists. Scan again to refresh the list.");
        }
        return full;
    }

    private static void EnsureFree(string full, string name)
    {
        if (File.Exists(full) || Directory.Exists(full))
        {
            throw new VentrailException($"There is already something called \"{name}\" there. Choose another name.");
        }
    }

    private static void MoveOnDisk(string from, string to, string relative)
    {
        try
        {
            if (Directory.Exists(from))
            {
                Directory.Move(from, to);
            }
            else
            {
                File.Move(from, to);
            }
        }
        catch (IOException)
        {
            throw InUse(relative);
        }
        catch (UnauthorizedAccessException)
        {
            throw InUse(relative);
        }
    }

    private static VentrailException InUse(string relative) =>
        new($"\"{Display(relative)}\" is open in another program (or a file inside it is). Close it and try again.");

    private static bool IsSameOrInside(string path, string folder)
    {
        string p = path.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string f = folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return p.StartsWith(f, StringComparison.OrdinalIgnoreCase);
    }

    // Relative path with forward slashes, the way Git and the rest of Ventrail write it.
    private static string Relative(string root, string full) =>
        Path.GetRelativePath(Path.GetFullPath(root), full).Replace('\\', '/');

    private static string Display(string relative) =>
        string.IsNullOrEmpty(relative) ? "the top of the repository" : relative.Replace('\\', '/');
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Ventrail.Services.Implementations;

/// <summary>
/// Spots files that programs make on their own and nobody means to save: Word's "~$" lock files,
/// Windows' Thumbs.db, macOS's .DS_Store, Python's caches, Jupyter's checkpoints and so on.
/// For each one it gives the .gitignore line that hides it (and others like it) from now on.
/// </summary>
public static class JunkFileDetector
{
    // (gitignore pattern, who makes these files) — checked in order, first match wins.
    private static readonly (string Pattern, Func<string, string[], bool> Matches, string MadeBy)[] Rules =
    {
        ("~$*", (name, _) => name.StartsWith("~$", StringComparison.Ordinal),
            "lock files Word, Excel and PowerPoint make while a document is open"),
        (".~lock.*#", (name, _) => name.StartsWith(".~lock.", StringComparison.Ordinal) && name.EndsWith("#", StringComparison.Ordinal),
            "lock files LibreOffice makes while a document is open"),
        ("Thumbs.db", (name, _) => name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase),
            "picture previews Windows keeps"),
        ("ehthumbs.db", (name, _) => name.Equals("ehthumbs.db", StringComparison.OrdinalIgnoreCase),
            "picture previews Windows keeps"),
        ("desktop.ini", (name, _) => name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase),
            "folder settings Windows keeps"),
        (".DS_Store", (name, _) => name.Equals(".DS_Store", StringComparison.Ordinal),
            "folder settings a Mac keeps"),
        ("__pycache__/", (_, dirs) => dirs.Contains("__pycache__"),
            "Python's cache"),
        ("*.pyc", (name, _) => name.EndsWith(".pyc", StringComparison.OrdinalIgnoreCase),
            "Python's cache"),
        (".ipynb_checkpoints/", (_, dirs) => dirs.Contains(".ipynb_checkpoints"),
            "Jupyter's automatic checkpoints"),
        ("*.tmp", (name, _) => name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase),
            "temporary files"),
        ("*.swp", (name, _) => name.EndsWith(".swp", StringComparison.OrdinalIgnoreCase),
            "temporary files from text editors"),
    };

    /// <summary>The .gitignore line for this file, or null if it looks like a real file.</summary>
    public static string? PatternFor(string relativePath)
    {
        var parts = relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return null;
        }
        string name = parts[^1];
        string[] folders = parts[..^1];
        foreach (var rule in Rules)
        {
            if (rule.Matches(name, folders))
            {
                return rule.Pattern;
            }
        }
        return null;
    }

    public static bool IsJunk(string relativePath) => PatternFor(relativePath) is not null;

    /// <summary>Who makes the files a pattern hides, e.g. "picture previews Windows keeps".</summary>
    public static string Describe(string pattern) =>
        Rules.FirstOrDefault(r => r.Pattern == pattern).MadeBy ?? "temporary files";

    /// <summary>
    /// Adds the patterns that aren't there yet to the .gitignore text (which may be empty).
    /// Returns the new text, or the same text if every pattern was already listed.
    /// </summary>
    public static string AddToGitignore(string existing, IEnumerable<string> patterns)
    {
        var have = new HashSet<string>(existing.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()), StringComparer.Ordinal);
        var add = patterns.Distinct().Where(p => !have.Contains(p)).ToList();
        if (add.Count == 0)
        {
            return existing;
        }

        string text = existing;
        if (text.Length > 0 && !text.EndsWith("\n", StringComparison.Ordinal))
        {
            text += Environment.NewLine;
        }
        if (!have.Contains("# Temporary files Ventrail was asked to ignore"))
        {
            text += (text.Length > 0 ? Environment.NewLine : string.Empty) + "# Temporary files Ventrail was asked to ignore" + Environment.NewLine;
        }
        foreach (string p in add)
        {
            text += p + Environment.NewLine;
        }
        return text;
    }

    /// <summary>Writes the patterns into the folder's .gitignore. Returns true if the file changed.</summary>
    public static bool WriteGitignore(string repoRoot, IEnumerable<string> patterns)
    {
        string file = Path.Combine(repoRoot, ".gitignore");
        string existing = File.Exists(file) ? File.ReadAllText(file) : string.Empty;
        string updated = AddToGitignore(existing, patterns);
        if (updated == existing)
        {
            return false;
        }
        File.WriteAllText(file, updated);
        return true;
    }
}

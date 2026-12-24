using System;
using System.Collections.Generic;
using System.Linq;

namespace Ventrail.Models;

/// <summary>
/// What a changed file's comparison says about it, in a few words: where the changes are (for the
/// suggested message), how much changed (for save reminders) and whether most of the file's contents
/// disappeared (for warnings). Worked out on this computer, in the background after a scan.
/// </summary>
public sealed record ChangeInsight(IReadOnlyList<string> Phrases, string Detail, int AmountChanged, int LostPercent)
{
    // Shorter files are left alone: losing half of a few lines is an ordinary edit.
    public const int MinContentToWatch = 500;

    // With more sections than this, naming one of them says little: "12 sections changed" is clearer.
    private const int MaxPartsToName = 6;

    /// <summary>
    /// Phrases: ways to finish "Update report.docx: ...", the most detailed first (none if there is
    /// nothing better to say than "Update"). Detail: one line for the description.
    /// </summary>
    public static ChangeInsight From(FileDiff diff)
    {
        var phrases = new List<string>();
        if (diff.ChangeText.Length > 0)
        {
            phrases.Add(diff.ChangeText);
        }
        else if (diff.CanShowLines)
        {
            int parts = diff.EditedParts.Count + diff.NewParts.Count + diff.RemovedParts.Count;
            if (parts > 0)
            {
                if (parts <= MaxPartsToName)
                {
                    phrases.Add(Describe(diff, 2));
                    phrases.Add(Describe(diff, 1));
                }
                if (parts > 1)
                {
                    phrases.Add($"{parts} {diff.PartNoun}s changed");
                }
            }
            else if (diff.Unit != "line" && Amounts(diff) is { Length: > 0 } amounts)
            {
                phrases.Add(amounts);   // a document without headings: "2 paragraphs changed"
            }
        }

        string detail = phrases.Count > 0 ? phrases[0] : diff.CanShowLines ? Amounts(diff) : string.Empty;
        return new ChangeInsight(phrases.Distinct().ToList(), detail, diff.LinesAdded + diff.LinesRemoved, Lost(diff));
    }

    // "add 3.4 Ethics and edit 3.2 Data collection"
    private static string Describe(FileDiff diff, int max)
    {
        string? Say(string verb, List<string> names)
        {
            if (names.Count == 0)
            {
                return null;
            }
            if (names.Count <= max)
            {
                return $"{verb} {string.Join(" and ", names)}";
            }
            int others = names.Count - 1;
            return $"{verb} {names[0]} and {others} other {diff.PartNoun}{(others == 1 ? "" : "s")}";
        }

        var said = new[] { Say("add", diff.NewParts), Say("edit", diff.EditedParts), Say("remove", diff.RemovedParts) }
            .Where(s => s != null).ToList();
        return said.Count == 1 ? said[0]! : string.Join(", ", said.Take(said.Count - 1)) + " and " + said[^1];
    }

    // "2 paragraphs changed, 1 added": an old and a new one together are one changed paragraph.
    private static string Amounts(FileDiff diff)
    {
        if (diff.IsTruncated)
        {
            return "many changes";
        }
        int changed = Math.Min(diff.LinesAdded, diff.LinesRemoved);
        var parts = new List<string>();
        foreach (var (n, what) in new[] { (changed, "changed"), (diff.LinesAdded - changed, "added"), (diff.LinesRemoved - changed, "removed") })
        {
            if (n > 0)
            {
                parts.Add(parts.Count > 0 ? $"{n} {what}" : $"{n} {diff.Unit}{(n == 1 ? "" : "s")} {what}");
            }
        }
        return string.Join(", ", parts);
    }

    // How much of the file's contents is gone, if it is more than half (else 0).
    private static int Lost(FileDiff diff)
    {
        if (diff.ContentBefore is not { } before || diff.ContentAfter is not { } after
            || before < MinContentToWatch || after * 2 >= before)
        {
            return 0;
        }
        return (int)(100 * (before - after) / before);
    }
}

public enum UnusualKind
{
    ManyDeleted, Emptied, LostContent
}

/// <summary>
/// A change that may be a mistake, shown before the user saves over it. Saving is never blocked:
/// the older versions stay in the history either way.
/// </summary>
public sealed record UnusualChange(UnusualKind Kind, string FilePath, int Amount, string Title, string Text)
{
    public const int ManyDeletedFiles = 5;

    // The comparison has its own Undo changes button; deleted files have nothing left to look at.
    public string ActionText => Kind == UnusualKind.ManyDeleted ? "Bring them back" : "See what changed";

    /// <summary>Everything unusual in the list of changes, the most serious first.</summary>
    public static List<UnusualChange> Find(IEnumerable<FileAsset> changes)
    {
        var files = changes.ToList();
        var found = new List<UnusualChange>();

        // Moved and renamed files are "Renamed", so these are really gone from the folder.
        var deleted = files.Where(f => f.TrackStatus == "Deleted").ToList();
        if (deleted.Count >= ManyDeletedFiles)
        {
            string names = string.Join(", ", deleted.Take(2).Select(f => f.FileName));
            found.Add(new(UnusualKind.ManyDeleted, deleted[0].FilePath, deleted.Count, $"{deleted.Count} files are gone",
                $"{names} and {deleted.Count - 2} more were deleted since your last version. Did you mean to?"));
        }

        foreach (var f in files.Where(f => f.TrackStatus == "Modified" && f.SizeInBytes == 0))
        {
            found.Add(new(UnusualKind.Emptied, f.FilePath, 100, $"{f.FileName} is empty",
                "It had something in it in your last version, and now the file is 0 bytes. Did you mean to?"));
        }

        foreach (var f in files.Where(f => f.TrackStatus == "Modified" && f.SizeInBytes > 0 && f.Insight?.LostPercent > 0)
                               .OrderByDescending(f => f.Insight!.LostPercent))
        {
            int lost = f.Insight!.LostPercent;
            found.Add(new(UnusualKind.LostContent, f.FilePath, lost, $"{f.FileName} got much shorter",
                (lost == 100 ? "Everything" : $"About {lost}% of what") + " was in your last version is gone. Did you mean to?"));
        }
        return found;
    }
}

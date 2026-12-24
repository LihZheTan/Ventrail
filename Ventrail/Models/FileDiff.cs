using System.Collections.Generic;

namespace Ventrail.Models;

public enum DiffLineKind
{
    Context, Added, Removed, Hunk
}

/// <summary>One line of a text comparison.</summary>
public class DiffLine
{
    public DiffLineKind Kind { get; set; }
    public string Text { get; set; } = string.Empty;
    public int? OldLineNumber { get; set; }   // line number in the last saved version
    public int? NewLineNumber { get; set; }   // line number in the file on disk

    // "+" / "-" / " " gutter sign shown in front of the text.
    public string Sign => Kind switch
    {
        DiffLineKind.Added => "+",
        DiffLineKind.Removed => "−",
        _ => " "
    };
}

/// <summary>
/// What changed in one file since the last saved version. For files that can't be compared
/// line by line (Word, images, very large files) Lines is empty and Message explains why.
/// </summary>
public class FileDiff
{
    public string FilePath { get; set; } = string.Empty;
    public List<DiffLine> Lines { get; set; } = new();
    public int LinesAdded { get; set; }
    public int LinesRemoved { get; set; }
    public string? Message { get; set; }
    public bool IsTruncated { get; set; }

    // Extra line for special formats, e.g. "Notebook (Python): 2 cells changed, 1 new".
    public string? Note { get; set; }

    // Pictures are shown side by side instead of line by line: the saved copy (null for a new
    // picture) and the new copy (null for a deleted picture), as the file's raw bytes.
    public byte[]? OldImage { get; set; }
    public byte[]? NewImage { get; set; }
    public bool IsPicture => OldImage is not null || NewImage is not null;
    public bool HasOldImage => OldImage is not null;
    public bool HasNewImage => NewImage is not null;

    // ---- for suggested messages, save reminders and warnings (see ChangeInsight) ----

    // Which parts of the file the changes are in, such as "3.2 Data collection" or "slide 4".
    public string PartNoun { get; set; } = "section";
    public List<string> EditedParts { get; set; } = new();
    public List<string> NewParts { get; set; } = new();
    public List<string> RemovedParts { get; set; } = new();

    // A short text that says it better than the parts can, e.g. "2 cells changed, 1 row added".
    public string ChangeText { get; set; } = string.Empty;

    // How much text is in the saved copy and in the new one (null = not known).
    public long? ContentBefore { get; set; }
    public long? ContentAfter { get; set; }

    public bool CanShowLines => Lines.Count > 0;

    // The "nothing to show line by line" message: hidden when there are lines or pictures to show.
    public bool ShowsMessageOnly => !CanShowLines && !IsPicture;

    // What one row is: "line" for text files, "paragraph" for Word documents.
    public string Unit { get; set; } = "line";

    public string Summary => CanShowLines
        ? (Note != null ? Note + " · " : "") +
          $"{LinesAdded} {Unit}(s) added, {LinesRemoved} {Unit}(s) removed" + (IsTruncated ? " (first part shown)" : "")
        : Message ?? "No differences.";
}

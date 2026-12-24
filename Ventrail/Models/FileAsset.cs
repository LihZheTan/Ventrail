using CommunityToolkit.Mvvm.ComponentModel;

namespace Ventrail.Models;

/// <summary>
/// One changed file, as reported by a working-directory scan.
/// Observable because the storage advisor's verdict arrives a moment after the scan.
/// </summary>
public partial class FileAsset : ObservableObject
{
    public string FileName { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;      // path relative to the repo root (what Git uses)

    // "figures/" for "figures/chart.png", empty at the top level (shown greyed before the name).
    public string FolderPart => FilePath.Length > FileName.Length ? FilePath[..^FileName.Length] : string.Empty;
    public long SizeInBytes { get; set; }
    public string TrackStatus { get; set; } = "Untracked";    // Added, Modified, Deleted, Renamed

    // True when the change is in the staging index and will go into the next commit.
    public bool IsStaged { get; set; }

    // Files at or above this size get a "Large" badge and a warning before saving, because every
    // version keeps a full copy. Used only when the AI advisor isn't available.
    public const long LargeFileBytes = 50L * 1024 * 1024;

    public bool IsLarge => SizeInBytes >= LargeFileBytes;

    // Friendly type name, e.g. "DOCX file".
    public string FileType
    {
        get
        {
            string ext = System.IO.Path.GetExtension(FileName).TrimStart('.');
            return string.IsNullOrEmpty(ext) ? "File" : $"{ext.ToUpperInvariant()} file";
        }
    }

    // Icon glyph (Segoe Fluent / MDL2) for the kind of file, shown in the staging list.
    public string TypeGlyph => System.IO.Path.GetExtension(FileName).ToLowerInvariant() switch
    {
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".tif" or ".tiff" or ".svs" or ".psd" => "\uEB9F", // picture
        ".mp4" or ".mov" or ".avi" or ".mkv" => "\uE714",                                                    // video
        ".mp3" or ".wav" or ".flac" => "\uE8D6",                                                              // audio
        ".cs" or ".py" or ".js" or ".ts" or ".java" or ".cpp" or ".json" or ".xml" or ".xaml" => "\uE943",  // code
        ".zip" or ".7z" or ".rar" or ".tar" or ".gz" => "\uE7B8",                                           // archive
        ".docx" or ".doc" or ".pdf" or ".txt" or ".md" or ".xlsx" or ".csv" or ".pptx" => "\uE8A5",          // document
        _ => "\uE7C3"                                                                                        // other
    };

    // ---- the "go back to the last saved version" button above the comparison ----
    // One action (Git's "discard changes"), but what it does depends on the change, so its
    // label says it: a deleted file comes BACK, a new file goes AWAY, an edit is undone.

    public string UndoLabel => TrackStatus switch
    {
        "Deleted" => "Restore file",
        "Added" => "Remove",
        "Renamed" => "Undo rename",
        _ => "Undo changes"
    };

    public string UndoTip => TrackStatus switch
    {
        "Deleted" => "Bring this file back as it was in the last saved version",
        "Added" => "This file was never saved in a version. Remove it from the folder (it goes to the Recycle Bin).",
        "Renamed" => "Go back to the old name, as in the last saved version. The current copy goes to the Recycle Bin.",
        _ => "Throw away your edits and go back to the last saved version. The current copy goes to the Recycle Bin."
    };

    public string UndoGlyph => TrackStatus switch
    {
        "Deleted" => "",   // restore arrow
        "Added" => "",     // bin
        _ => ""            // undo
    };

    // Restoring a deleted file loses nothing, so its button isn't shown in red.
    public bool IsUndoDestructive => TrackStatus != "Deleted";

    public string DisplaySize => FormatSize(SizeInBytes);

    public static string FormatSize(long bytes)
    {
        return bytes switch
        {
            < 1024 => $"{bytes} B",
            < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
            < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):F1} MB",
            _ => $"{bytes / (1024.0 * 1024 * 1024):F2} GB"
        };
    }

    // The storage advisor's verdict (null = not classified yet, a deleted file,
    // or the model could not be loaded). Filled in after the scan, so the list updates live.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHeavy), nameof(StorageBadge), nameof(HasStorageBadge), nameof(StorageBadgeTip))]
    private FileClassification? _classification;

    // What its comparison says in a few words (null = not compared yet, or not a changed document).
    // Also filled in after the scan.
    public ChangeInsight? Insight { get; set; }

    public bool IsHeavy => Classification?.IsHeavy == true;

    // Badge in the changes list: the model's "Heavy" verdict, or the size rule if the model
    // isn't available.
    public string? StorageBadge => IsHeavy ? "Heavy" : Classification is null && IsLarge ? "Large" : null;
    public bool HasStorageBadge => StorageBadge is not null;
    public string StorageBadgeTip => Classification?.Summary
        ?? "Large file: every saved version keeps a full copy of it";
}

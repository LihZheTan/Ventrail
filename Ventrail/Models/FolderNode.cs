using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Ventrail.Models;

/// <summary>One entry in the workspace tree (Files page).</summary>
public partial class FolderNode : ObservableObject
{
    public string Name { get; set; } = string.Empty;

    // Relative to the repository folder, with forward slashes ("notes/todo.md").
    public string RelativePath { get; set; } = string.Empty;
    public bool IsFolder { get; set; }
    public List<FolderNode> Children { get; set; } = new();

    // Kept across a rebuild of the tree, so folders the user opened stay open.
    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _isSelected;

    // Shown in the hover tooltip on the Files page.
    public string KindText => IsFolder
        ? (Children.Count == 0 ? "Folder" : $"Folder · {Children.Count} item{(Children.Count == 1 ? "" : "s")} inside")
        : "File";

    public string HoverHint => IsFolder
        ? "Click to see details. Double-click or use the arrow to show what's inside. Right-click for more."
        : "Click to see details. Double-click to open it in its usual app. Right-click for more.";

    // Segoe Fluent / MDL2 icon glyphs: folder or document.
    public string Icon => IsFolder ? "" : "";
}

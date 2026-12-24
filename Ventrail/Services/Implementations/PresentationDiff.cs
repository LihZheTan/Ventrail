using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using Ventrail.Models;

namespace Ventrail.Services.Implementations;

/// <summary>
/// Compares two copies of a PowerPoint presentation (.pptx) slide by slide: the text on each slide
/// and its speaker notes. Pictures, layout and animations are not compared.
/// </summary>
public static class PresentationDiff
{
    public static bool IsPresentation(string filePath) => filePath.EndsWith(".pptx", StringComparison.OrdinalIgnoreCase);

    /// <summary>Each slide's paragraphs in order (notes start with "Notes: "), or null if it isn't a readable .pptx.</summary>
    public static List<List<string>>? ReadSlides(byte[] file)
    {
        try
        {
            using var package = new OfficePackage(file);
            string main = package.Related("").FirstOrDefault(r => r.Type == "officeDocument").Path ?? "ppt/presentation.xml";
            XElement? presentation = package.Load(main)?.Root;
            if (presentation is null || presentation.Name.LocalName != "presentation")
            {
                return null;
            }

            XNamespace ns = presentation.Name.Namespace;
            var related = package.Related(main);
            var slides = new List<List<string>>();
            foreach (XElement id in presentation.Element(ns + "sldIdLst")?.Elements(ns + "sldId") ?? Enumerable.Empty<XElement>())
            {
                string? path = related.FirstOrDefault(p => p.Id == OfficePackage.LinkId(id)).Path;
                if (path is null || package.Load(path) is not { } slide)
                {
                    return null;
                }
                List<string> text = Paragraphs(slide, notes: false);
                string? notesPath = package.Related(path).FirstOrDefault(p => p.Type == "notesSlide").Path;
                if (notesPath != null && package.Load(notesPath) is { } notes)
                {
                    text.AddRange(Paragraphs(notes, notes: true).Select(p => "Notes: " + p));
                }
                slides.Add(text);
            }
            return slides;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;   // not a zip, damaged, password-protected, or not a presentation
        }
    }

    private static List<string> Paragraphs(XDocument slide, bool notes)
    {
        var result = new List<string>();
        foreach (XElement p in slide.Descendants().Where(e => e.Name.LocalName == "p" && e.Name.NamespaceName.Contains("drawingml")))
        {
            // Fields hold what PowerPoint fills in by itself (slide number, today's date).
            string text = string.Concat(p.Elements().Select(e => e.Name.LocalName switch
            {
                "r" => e.Element(e.Name.Namespace + "t")?.Value ?? "",
                "br" => " ",
                _ => ""
            })).Trim();
            if (text.Length > 0)
            {
                result.Add(text);
            }
        }
        return result;
    }

    /// <summary>
    /// Null copies mean the file didn't exist on that side. Returns null if a copy that exists
    /// can't be read as a presentation.
    /// </summary>
    public static FileDiff? Build(string filePath, byte[]? oldFile, byte[]? newFile, int maxLines = 3000)
    {
        List<List<string>>? before = oldFile is null ? new() : ReadSlides(oldFile), after = newFile is null ? new() : ReadSlides(newFile);
        if (before is null || after is null)
        {
            return null;
        }

        var diff = new FileDiff { FilePath = filePath };
        int changed = 0, added = 0, removed = 0;

        bool Alike(int o, int n)
        {
            int same = before[o].Intersect(after[n]).Count();
            return same > 0 && same * 3 >= Math.Max(before[o].Count, after[n].Count);
        }
        static string Key(List<string> slide) => string.Join('\n', slide);
        static string Title(List<string> slide) =>
            slide.Count == 0 || slide[0].StartsWith("Notes: ") ? "" : $" ({(slide[0].Length > 50 ? slide[0][..50] + "…" : slide[0])})";

        void Whole(List<string> slide, int number, DiffLineKind kind)
        {
            bool isNew = kind == DiffLineKind.Added;
            diff.Lines.Add(new DiffLine { Kind = DiffLineKind.Hunk, Text = $"{(isNew ? "New" : "Deleted")} slide {number}{Title(slide)}" });
            foreach (string text in slide.DefaultIfEmpty("(no text on this slide)"))
            {
                diff.Lines.Add(new DiffLine { Kind = kind, Text = text, NewLineNumber = isNew ? number : null, OldLineNumber = isNew ? null : number });
            }
        }

        foreach (var (o, n) in SequenceAligner.Pair(before.Select(Key).ToList(), after.Select(Key).ToList(), Alike))
        {
            if (o < 0)
            {
                Whole(after[n], n + 1, DiffLineKind.Added);
                diff.NewParts.Add($"slide {n + 1}");
                added++;
            }
            else if (n < 0)
            {
                Whole(before[o], o + 1, DiffLineKind.Removed);
                diff.RemovedParts.Add($"slide {o + 1}");
                removed++;
            }
            else if (Key(before[o]) != Key(after[n]))
            {
                changed++;
                diff.EditedParts.Add($"slide {n + 1}");
                diff.Lines.Add(new DiffLine { Kind = DiffLineKind.Hunk, Text = $"Slide {n + 1}{Title(after[n])}" });
                int i = 0, j = 0;
                foreach (var (so, sn) in SequenceAligner.Same(before[o], after[n]).Append((before[o].Count, after[n].Count)))
                {
                    while (i < so)
                    {
                        diff.Lines.Add(new DiffLine { Kind = DiffLineKind.Removed, Text = before[o][i++], OldLineNumber = o + 1 });
                    }
                    while (j < sn)
                    {
                        diff.Lines.Add(new DiffLine { Kind = DiffLineKind.Added, Text = after[n][j++], NewLineNumber = n + 1 });
                    }
                    if (so < before[o].Count)
                    {
                        diff.Lines.Add(new DiffLine { Kind = DiffLineKind.Context, Text = after[n][j], OldLineNumber = o + 1, NewLineNumber = n + 1 });
                        i++;
                        j++;
                    }
                }
            }
        }

        diff.PartNoun = "slide";
        diff.ContentBefore = before.Sum(s => s.Sum(t => (long)t.Length));
        diff.ContentAfter = after.Sum(s => s.Sum(t => (long)t.Length));
        diff.LinesAdded = diff.Lines.Count(l => l.Kind == DiffLineKind.Added);
        diff.LinesRemoved = diff.Lines.Count(l => l.Kind == DiffLineKind.Removed);
        if (diff.Lines.Count == 0)
        {
            diff.ChangeText = "pictures, layout or formatting";
            diff.Message = before.Count + after.Count == 0 ? "This presentation has no slides."
                : "The text and notes are the same. Only pictures, layout or formatting changed.";
        }
        if (diff.Lines.Count > maxLines)
        {
            diff.Lines.RemoveRange(maxLines, diff.Lines.Count - maxLines);
            diff.IsTruncated = true;
        }

        var parts = new[] { (changed, "changed"), (added, "added"), (removed, "removed") }
            .Where(p => p.Item1 > 0).Select(p => $"{p.Item1} {(p.Item1 == 1 ? "slide" : "slides")} {p.Item2}");
        diff.Note = $"PowerPoint: {string.Join(", ", parts)}".TrimEnd(' ', ':') + " (text and notes only)";
        return diff;
    }
}

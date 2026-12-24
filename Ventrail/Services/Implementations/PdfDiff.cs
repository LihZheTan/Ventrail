using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using Ventrail.Models;

namespace Ventrail.Services.Implementations;

/// <summary>
/// Compares two copies of a PDF by their text, sentence by sentence. A PDF stores positioned letters,
/// not paragraphs, so one added word can move every line after it. Comparing sentences instead of
/// lines or pages keeps that from showing as a change. The text is read with the PdfPig library.
/// </summary>
public static class PdfDiff
{
    private const int MaxPages = 500;

    public static bool IsPdf(string filePath) => filePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);

    /// <summary>The sentences with their page numbers, or null if it isn't a readable PDF.</summary>
    public static List<(string Text, int Page)>? ReadSentences(byte[] file, out bool tooLong)
    {
        tooLong = false;
        try
        {
            using PdfDocument pdf = PdfDocument.Open(file);
            if (pdf.NumberOfPages > MaxPages)
            {
                tooLong = true;
                return null;
            }
            var sentences = new List<(string, int)>();
            foreach (Page page in pdf.GetPages())
            {
                string text = ContentOrderTextExtractor.GetText(page, true).Replace("\r\n", "\n");
                foreach (string block in Regex.Split(text, @"\n\s*\n"))
                {
                    string paragraph = Regex.Replace(block, @"\s+", " ").Trim();
                    if (paragraph.Length == 0 || paragraph == page.Number.ToString(CultureInfo.InvariantCulture))
                    {
                        continue;   // empty, or just the page number
                    }
                    sentences.AddRange(Regex.Split(paragraph, @"(?<=[.!?])\s+(?=[\p{Lu}\d""“(])").Select(s => (s, page.Number)));
                }
            }
            return sentences;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;   // damaged, password-protected, or not a PDF
        }
    }

    /// <summary>
    /// Null copies mean the file didn't exist on that side. Returns null if a copy that exists
    /// can't be read as a PDF.
    /// </summary>
    public static FileDiff? Build(string filePath, byte[]? oldFile, byte[]? newFile, int maxLines = 3000)
    {
        bool oldTooLong = false, newTooLong = false;
        var before = oldFile is null ? new() : ReadSentences(oldFile, out oldTooLong);
        var after = newFile is null ? new() : ReadSentences(newFile, out newTooLong);
        var diff = new FileDiff { FilePath = filePath, Unit = "sentence", Note = "PDF: text only (pictures and layout aren't compared)" };
        if (oldTooLong || newTooLong)
        {
            diff.Message = $"This PDF has more than {MaxPages} pages, which is too long to compare. You can still go back to the saved copy of the whole file.";
            return diff;
        }
        if (before is null || after is null)
        {
            return null;
        }
        if ((oldFile != null && before.Count == 0) || (newFile != null && after.Count == 0))
        {
            diff.Message = "This PDF has no text that can be read (it may be made of scanned pages), so its text can't be compared.";
            return diff;
        }

        int page = -1, o = 0, n = 0;
        void Add(DiffLineKind kind, (string Text, int Page) sentence)
        {
            if (sentence.Page != page)
            {
                page = sentence.Page;
                diff.Lines.Add(new DiffLine { Kind = DiffLineKind.Hunk, Text = $"Page {page}" });
            }
            diff.Lines.Add(new DiffLine
            {
                Kind = kind,
                Text = sentence.Text,
                OldLineNumber = kind == DiffLineKind.Removed ? sentence.Page : null,
                NewLineNumber = kind == DiffLineKind.Added ? sentence.Page : null
            });
        }

        var same = SequenceAligner.Same(before.Select(s => s.Text).ToList(), after.Select(s => s.Text).ToList());
        foreach (var (so, sn) in same.Append((before.Count, after.Count)))
        {
            while (o < so)
            {
                Add(DiffLineKind.Removed, before[o++]);
            }
            while (n < sn)
            {
                Add(DiffLineKind.Added, after[n++]);
            }
            o++;
            n++;
        }

        // Which pages: those of the new copy, unless text was only removed.
        var pages = diff.Lines.Where(l => l.NewLineNumber != null).Select(l => l.NewLineNumber).ToList();
        if (pages.Count == 0)
        {
            pages = diff.Lines.Where(l => l.OldLineNumber != null).Select(l => l.OldLineNumber).ToList();
        }
        diff.PartNoun = "page";
        diff.EditedParts = pages.Distinct().Select(p => $"page {p}").ToList();
        diff.ContentBefore = before.Sum(s => (long)s.Text.Length);
        diff.ContentAfter = after.Sum(s => (long)s.Text.Length);
        diff.LinesAdded = diff.Lines.Count(l => l.Kind == DiffLineKind.Added);
        diff.LinesRemoved = diff.Lines.Count(l => l.Kind == DiffLineKind.Removed);
        if (diff.Lines.Count == 0)
        {
            diff.ChangeText = "pictures or layout";
            diff.Message = "The text is the same. Only pictures, layout or the file's details changed.";
        }
        if (diff.Lines.Count > maxLines)
        {
            diff.Lines.RemoveRange(maxLines, diff.Lines.Count - maxLines);
            diff.IsTruncated = true;
        }
        return diff;
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;
using Ventrail.Models;

namespace Ventrail.Services.Implementations;

/// <summary>
/// Compares two copies of a Word document (.docx) by their text, paragraph by paragraph.
/// A .docx is a zip file; its text is in word/document.xml as w:p (paragraph) elements holding
/// w:t (text) runs. Formatting, pictures and layout are not compared, and the note says so.
/// </summary>
public static class WordDocumentDiff
{
    private const string WordNs = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const int ContextParagraphs = 1;   // unchanged paragraphs shown around each change

    public static bool IsWordDocument(string filePath) =>
        filePath.EndsWith(".docx", StringComparison.OrdinalIgnoreCase);

    /// <summary>The document's paragraphs as plain text, or null if it isn't a readable .docx.</summary>
    public static List<string>? ReadParagraphs(byte[] docx)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(docx), ZipArchiveMode.Read);
            var entry = zip.GetEntry("word/document.xml");
            if (entry is null)
            {
                return null;
            }

            var paragraphs = new List<string>();
            var current = new StringBuilder();
            bool inParagraph = false, inText = false;
            using var reader = XmlReader.Create(entry.Open(), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            while (reader.Read())
            {
                if (inText && reader.NodeType is XmlNodeType.Text or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace
                                                or XmlNodeType.CDATA)
                {
                    current.Append(reader.Value);
                    continue;
                }
                if (reader.NamespaceURI != WordNs)
                {
                    continue;
                }
                if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "t")
                {
                    inText = false;
                    continue;
                }
                if (reader.NodeType == XmlNodeType.Element)
                {
                    switch (reader.LocalName)
                    {
                        case "p":
                            inParagraph = true;
                            current.Clear();
                            if (reader.IsEmptyElement)
                            {
                                paragraphs.Add(string.Empty);
                                inParagraph = false;
                            }
                            break;
                        case "t":
                            inText = !reader.IsEmptyElement;
                            break;
                        case "tab":
                            current.Append('\t');
                            break;
                        case "br":
                        case "cr":
                            current.Append(' ');
                            break;
                    }
                }
                else if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "p" && inParagraph)
                {
                    paragraphs.Add(current.ToString());
                    inParagraph = false;
                }
            }
            return paragraphs;
        }
        catch (Exception)
        {
            return null;   // not a zip, damaged, or not a Word document
        }
    }

    /// <summary>
    /// Paragraph-by-paragraph comparison of two copies (null = the file didn't exist on that side).
    /// Returns null if a copy that exists can't be read as a Word document.
    /// </summary>
    public static FileDiff? Build(string filePath, byte[]? oldDocx, byte[]? newDocx, int maxLines = 3000)
    {
        List<string>? before = oldDocx is null ? new List<string>() : ReadParagraphs(oldDocx);
        List<string>? after = newDocx is null ? new List<string>() : ReadParagraphs(newDocx);
        if (before is null || after is null)
        {
            return null;
        }

        // Empty paragraphs are spacing, not content: leave them out so they don't show as changes.
        var oldParas = before.Select((text, i) => (Text: text, No: i + 1)).Where(p => p.Text.Trim().Length > 0).ToList();
        var newParas = after.Select((text, i) => (Text: text, No: i + 1)).Where(p => p.Text.Trim().Length > 0).ToList();

        var diff = new FileDiff
        {
            FilePath = filePath,
            Unit = "paragraph",
            Note = "Word document: text compared paragraph by paragraph (formatting and pictures aren't compared)"
        };

        // Every paragraph as same / removed / added, in order.
        var all = new List<DiffLine>();
        int o = 0, n = 0;
        var same = NotebookDiff.Lcs(oldParas.Select(p => p.Text).ToList(), newParas.Select(p => p.Text).ToList());
        foreach (var (so, sn) in same.Append((oldParas.Count, newParas.Count)))
        {
            while (o < so)
            {
                all.Add(new DiffLine { Kind = DiffLineKind.Removed, Text = oldParas[o].Text, OldLineNumber = oldParas[o++].No });
            }
            while (n < sn)
            {
                all.Add(new DiffLine { Kind = DiffLineKind.Added, Text = newParas[n].Text, NewLineNumber = newParas[n++].No });
            }
            if (so < oldParas.Count)
            {
                all.Add(new DiffLine { Kind = DiffLineKind.Context, Text = oldParas[so].Text,
                                       OldLineNumber = oldParas[o++].No, NewLineNumber = newParas[n++].No });
            }
        }

        // Keep the changes plus one paragraph either side, with "Around paragraph N" between groups.
        var keep = new bool[all.Count];
        for (int i = 0; i < all.Count; i++)
        {
            if (all[i].Kind != DiffLineKind.Context)
            {
                for (int k = Math.Max(0, i - ContextParagraphs); k <= Math.Min(all.Count - 1, i + ContextParagraphs); k++)
                {
                    keep[k] = true;
                }
            }
        }
        for (int i = 0; i < all.Count; i++)
        {
            if (!keep[i])
            {
                continue;
            }
            if (i == 0 || !keep[i - 1])
            {
                int at = all[i].NewLineNumber ?? all[i].OldLineNumber ?? 1;
                diff.Lines.Add(new DiffLine { Kind = DiffLineKind.Hunk, Text = $"Around paragraph {at}" });
            }
            if (diff.Lines.Count >= maxLines)
            {
                diff.IsTruncated = true;
                break;
            }
            diff.Lines.Add(all[i]);
        }

        diff.LinesAdded = diff.Lines.Count(l => l.Kind == DiffLineKind.Added);
        diff.LinesRemoved = diff.Lines.Count(l => l.Kind == DiffLineKind.Removed);
        if (diff.Lines.Count == 0)
        {
            diff.Message = oldDocx is null || newDocx is null
                ? "This Word document has no text."
                : "The text is the same. Only formatting, pictures or layout changed.";
        }
        return diff;
    }
}

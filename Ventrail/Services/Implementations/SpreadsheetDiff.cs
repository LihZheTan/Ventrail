using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Ventrail.Models;

namespace Ventrail.Services.Implementations;

/// <summary>
/// Compares two copies of an Excel workbook (.xlsx) cell by cell: values and formulas. Formatting,
/// charts and pictures are not compared.
/// </summary>
public static class SpreadsheetDiff
{
    private const int MaxCells = 500_000;

    private sealed class TooLargeException : Exception { }

    private enum NumberKind { Plain, Percent, Date, Time, DateTime }

    public static bool IsSpreadsheet(string filePath) => filePath.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Null copies mean the file didn't exist on that side. Returns null if a copy that exists
    /// can't be read as a workbook.
    /// </summary>
    public static FileDiff? Build(string filePath, byte[]? oldFile, byte[]? newFile, int maxLines = 3000)
    {
        try
        {
            List<TableSheet>? before = oldFile is null ? new() : ReadSheets(oldFile);
            List<TableSheet>? after = newFile is null ? new() : ReadSheets(newFile);
            return before is null || after is null ? null
                : TableDiff.Build(filePath, "Excel workbook", before, after,
                    "The cell values and formulas are the same. Only formatting, charts or pictures changed.", maxLines);
        }
        catch (TooLargeException)
        {
            return new FileDiff { FilePath = filePath, Message = "This workbook has too many cells to compare. You can still go back to the saved copy of the whole file." };
        }
    }

    /// <summary>The workbook's sheets with their filled cells, or null if it isn't a readable .xlsx.</summary>
    public static List<TableSheet>? ReadSheets(byte[] file)
    {
        try
        {
            using var package = new OfficePackage(file);
            string workbookPath = package.Related("").FirstOrDefault(r => r.Type == "officeDocument").Path ?? "xl/workbook.xml";
            XElement? workbook = package.Load(workbookPath)?.Root;
            if (workbook is null || workbook.Name.LocalName != "workbook")
            {
                return null;
            }

            XNamespace ns = workbook.Name.Namespace;
            var related = package.Related(workbookPath);
            string? Part(string type) => related.FirstOrDefault(p => p.Type == type).Path;
            List<string> shared = Part("sharedStrings") is { } s ? ReadSharedStrings(package, s) : new();
            NumberKind[] styles = Part("styles") is { } st ? ReadStyles(package.Load(st)) : Array.Empty<NumberKind>();
            bool from1904 = (string?)workbook.Element(ns + "workbookPr")?.Attribute("date1904") is "1" or "true";

            var sheets = new List<TableSheet>();
            int cells = 0;
            foreach (XElement sheet in workbook.Element(ns + "sheets")?.Elements(ns + "sheet") ?? Enumerable.Empty<XElement>())
            {
                var part = related.FirstOrDefault(p => p.Id == OfficePackage.LinkId(sheet));
                if (part.Type != "worksheet")
                {
                    continue;   // a chart on its own sheet has no cells
                }
                using XmlReader? reader = package.Open(part.Path);
                if (reader is null)
                {
                    return null;
                }
                sheets.Add(new TableSheet((string?)sheet.Attribute("name") ?? "Sheet", (string?)sheet.Attribute("sheetId") ?? "",
                    ReadRows(reader, shared, styles, from1904, ref cells)));
            }
            return sheets;
        }
        catch (Exception ex) when (ex is not TooLargeException and not OutOfMemoryException)
        {
            return null;   // not a zip, damaged, password-protected, or not a workbook
        }
    }

    private static List<TableRow> ReadRows(XmlReader reader, List<string> shared, NumberKind[] styles, bool from1904, ref int cells)
    {
        var rows = new List<TableRow>();
        var sharedFormulas = new Dictionary<string, string>();
        TableRow? row = null;
        int lastRow = 0, lastColumn = 0;

        reader.Read();
        while (!reader.EOF)
        {
            if (reader.NodeType != XmlNodeType.Element || reader.LocalName is not ("row" or "c"))
            {
                reader.Read();
                continue;
            }
            if (reader.LocalName == "row")
            {
                // Row and cell positions are optional: without them it is simply the next one.
                lastRow = int.TryParse(reader.GetAttribute("r"), out int number) ? number : lastRow + 1;
                lastColumn = 0;
                row = new TableRow(lastRow, new());
                rows.Add(row);
                reader.Read();
                continue;
            }

            var cell = (XElement)XNode.ReadFrom(reader);   // also moves past the cell
            lastColumn = ColumnNumber((string?)cell.Attribute("r")) ?? lastColumn + 1;
            if (row != null && ReadCell(cell, lastRow, lastColumn, shared, styles, from1904, sharedFormulas) is { } value)
            {
                if (++cells > MaxCells)
                {
                    throw new TooLargeException();
                }
                row.Cells[lastColumn] = value;
            }
        }
        rows.RemoveAll(r => r.Cells.Count == 0);
        return rows;
    }

    private static TableCell? ReadCell(XElement cell, int row, int column, List<string> shared, NumberKind[] styles,
                                       bool from1904, Dictionary<string, string> sharedFormulas)
    {
        XNamespace ns = cell.Name.Namespace;
        string raw = cell.Element(ns + "v")?.Value ?? "";
        string value = (string?)cell.Attribute("t") switch
        {
            "s" => int.TryParse(raw, out int i) && i >= 0 && i < shared.Count ? shared[i] : raw,
            "inlineStr" => PlainText(cell.Element(ns + "is")),
            "b" => raw == "1" ? "TRUE" : "FALSE",
            "str" or "e" or "d" => raw,
            _ => ShowNumber(raw, (int?)cell.Attribute("s") is { } s && s >= 0 && s < styles.Length ? styles[s] : NumberKind.Plain, from1904)
        };

        XElement? f = cell.Element(ns + "f");
        if (f is null)
        {
            return value.Length == 0 ? null : new TableCell(value);
        }

        // The key holds the formula with its references relative to the cell. When a row is added
        // above, Excel turns =B5*2 into =B6*2 all the way down: that isn't a change by the user.
        // Cells sharing one formula only name it, and the first one holds the text.
        string? group = (string?)f.Attribute("t") == "shared" ? (string?)f.Attribute("si") : null;
        string relative = f.Value.Length > 0 ? Relative(f.Value, row, column)
                        : group != null && sharedFormulas.TryGetValue(group, out var known) ? known : "";
        if (group != null && f.Value.Length > 0)
        {
            sharedFormulas[group] = relative;
        }
        string text = f.Value.Length > 0 ? $"{value} (={f.Value})" : $"{value} (formula)";
        return new TableCell(text.TrimStart(), value + "\u001d" + relative);
    }

    private static readonly Regex Reference = new(
        @"(?<![A-Za-z0-9_.$])(\$?)([A-Z]{1,3})(\$?)(\d{1,7})(?![A-Za-z0-9_(.])", RegexOptions.CultureInvariant);

    private static string Relative(string formula, int row, int column) => Reference.Replace(formula, m =>
    {
        int c = ColumnNumber(m.Groups[2].Value) ?? 0, r = int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
        return (m.Groups[3].Value == "$" ? $"R{r}" : $"R[{r - row}]") + (m.Groups[1].Value == "$" ? $"C{c}" : $"C[{c - column}]");
    });

    // "B4" or "B" → 2
    private static int? ColumnNumber(string? reference)
    {
        int column = 0;
        foreach (char ch in (reference ?? "").TakeWhile(char.IsAsciiLetterUpper).Take(3))
        {
            column = column * 26 + (ch - 'A' + 1);
        }
        return column == 0 ? null : column;
    }

    private static List<string> ReadSharedStrings(OfficePackage package, string part)
    {
        var strings = new List<string>();
        using XmlReader? reader = package.Open(part);
        if (reader is null)
        {
            return strings;
        }
        reader.Read();
        while (!reader.EOF)
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "si")
            {
                strings.Add(PlainText((XElement)XNode.ReadFrom(reader)));
            }
            else
            {
                reader.Read();
            }
        }
        return strings;
    }

    // Text can be split into runs with their own formatting; rPh holds pronunciation hints.
    private static string PlainText(XElement? item) => item is null ? "" : string.Concat(
        item.Descendants().Where(e => e.Name.LocalName == "t" && e.Parent?.Name.LocalName != "rPh").Select(e => e.Value));

    // Excel stores dates and percentages as plain numbers; only the cell's format says what they are.
    private static NumberKind[] ReadStyles(XDocument? styles)
    {
        if (styles?.Root is not { } root)
        {
            return Array.Empty<NumberKind>();
        }
        XNamespace ns = root.Name.Namespace;
        var custom = new Dictionary<int, string>();
        foreach (XElement f in root.Element(ns + "numFmts")?.Elements(ns + "numFmt") ?? Enumerable.Empty<XElement>())
        {
            custom[(int?)f.Attribute("numFmtId") ?? -1] = (string?)f.Attribute("formatCode") ?? "";
        }
        return (root.Element(ns + "cellXfs")?.Elements(ns + "xf") ?? Enumerable.Empty<XElement>())
            .Select(x => (int?)x.Attribute("numFmtId") ?? 0)
            .Select(id => custom.TryGetValue(id, out string? code) ? KindOf(code) : id switch
            {
                9 or 10 => NumberKind.Percent,
                >= 14 and <= 17 => NumberKind.Date,
                >= 18 and <= 21 or >= 45 and <= 47 => NumberKind.Time,
                22 => NumberKind.DateTime,
                _ => NumberKind.Plain
            }).ToArray();
    }

    private static NumberKind KindOf(string code)
    {
        // Leave out quoted text, escaped characters and [colours], which may contain any letters.
        code = Regex.Replace(code.Split(';')[0], "\"[^\"]*\"|\\\\.|_.|\\[(?![hms]+\\])[^\\]]*\\]", "", RegexOptions.IgnoreCase).ToLowerInvariant();
        bool time = code.Contains('h') || code.Contains('s');
        bool date = code.Contains('d') || code.Contains('y') || (code.Contains('m') && !time);
        return code.Contains('%') ? NumberKind.Percent
             : code.Contains("general") ? NumberKind.Plain
             : date && time ? NumberKind.DateTime : date ? NumberKind.Date : time ? NumberKind.Time : NumberKind.Plain;
    }

    private static string ShowNumber(string raw, NumberKind kind, bool from1904)
    {
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
        {
            return raw;
        }
        if (kind == NumberKind.Percent)
        {
            return (number * 100).ToString("G12", CultureInfo.InvariantCulture) + "%";
        }
        double day = from1904 ? number + 1462 : number;
        if (kind != NumberKind.Plain && day >= 0 && day < 2_958_466)
        {
            DateTime when = DateTime.FromOADate(day > 0 && day < 60 && !from1904 ? day + 1 : day);   // Excel counts a 29 Feb 1900
            string format = kind switch { NumberKind.Date => "d MMM yyyy", NumberKind.Time => "HH:mm:ss", _ => "d MMM yyyy HH:mm" };
            return kind == NumberKind.Time && day >= 1 ? $"{number * 24:0.##} hours" : when.ToString(format, CultureInfo.InvariantCulture);
        }
        return number.ToString("G15", CultureInfo.InvariantCulture);   // 0.30000000000000004 → 0.3, as Excel shows it
    }
}

/// <summary>Compares two copies of a CSV file cell by cell.</summary>
public static class CsvDiff
{
    private const int MaxCells = 500_000;

    public static bool IsCsv(string filePath) => filePath.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);

    /// <summary>Returns null if a copy isn't a table (the file is then compared line by line as text).</summary>
    public static FileDiff? Build(string filePath, byte[]? oldFile, byte[]? newFile, int maxLines = 3000)
    {
        List<TableRow>? before = oldFile is null ? new() : ReadRows(oldFile), after = newFile is null ? new() : ReadRows(newFile);
        if (before is null || after is null)
        {
            return null;
        }
        // Both sides are always "the table", so a new file shows its rows as added.
        return TableDiff.Build(filePath, "CSV table",
            oldFile is null ? new() : new() { new TableSheet("", "", before) },
            newFile is null ? new() : new() { new TableSheet("", "", after) },
            "The cell values are the same. Only the way the file is written (such as quotes or line endings) changed.", maxLines);
    }

    /// <summary>The rows with their filled cells, or null if there aren't at least two columns.</summary>
    public static List<TableRow>? ReadRows(byte[] file)
    {
        string text = Decode(file);
        if (text.Contains('\0'))
        {
            return null;
        }
        if (Separator(text) is not { } separator)
        {
            return text.Trim().Length == 0 ? new() : null;
        }

        var rows = new List<TableRow>();
        var cells = new SortedDictionary<int, TableCell>();
        var cell = new StringBuilder();
        int column = 1, number = 1, total = 0;
        bool quoted = false;

        void EndCell()
        {
            if (cell.Length > 0)
            {
                cells[column] = new TableCell(cell.ToString());
                total++;
            }
            cell.Clear();
            column++;
        }
        void EndRow()
        {
            EndCell();
            if (cells.Count > 0)
            {
                rows.Add(new TableRow(number, cells));
                cells = new();
            }
            number++;
            column = 1;
        }

        for (int i = 0; i < text.Length && total <= MaxCells; i++)
        {
            char ch = text[i];
            if (quoted)
            {
                if (ch != '"')
                {
                    cell.Append(ch);
                }
                else if (i + 1 < text.Length && text[i + 1] == '"')
                {
                    cell.Append('"');   // "" inside quotes is one quote mark
                    i++;
                }
                else
                {
                    quoted = false;
                }
            }
            else if (ch == '"' && cell.Length == 0)
            {
                quoted = true;
            }
            else if (ch == separator)
            {
                EndCell();
            }
            else if (ch is '\n' or '\r')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }
                EndRow();
            }
            else
            {
                cell.Append(ch);
            }
        }
        if (cell.Length > 0 || cells.Count > 0)
        {
            EndRow();
        }
        return quoted || total > MaxCells ? null : rows;   // a quote that never closes: not a proper CSV
    }

    private static string Decode(byte[] file)
    {
        if (file.Length >= 2 && file[0] == 0xFF && file[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(file, 2, file.Length - 2);
        }
        if (file.Length >= 2 && file[0] == 0xFE && file[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(file, 2, file.Length - 2);
        }
        int start = file.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ? 3 : 0;
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(file, start, file.Length - start);
        }
        catch (ArgumentException)
        {
            return Encoding.Latin1.GetString(file);   // older Excel exports
        }
    }

    // Excel writes ";" instead of "," in some languages. The first line shows which one is used.
    private static char? Separator(string text)
    {
        var found = new Dictionary<char, int> { [','] = 0, [';'] = 0, ['\t'] = 0 };
        bool quoted = false, any = false;
        foreach (char ch in text)
        {
            if (ch == '"')
            {
                quoted = !quoted;
            }
            else if (!quoted && ch is '\n' or '\r' && any)
            {
                break;
            }
            else if (!quoted && found.ContainsKey(ch))
            {
                found[ch]++;
            }
            any |= ch is not ('\n' or '\r');
        }
        var best = found.MaxBy(f => f.Value);
        return best.Value > 0 ? best.Key : null;
    }
}

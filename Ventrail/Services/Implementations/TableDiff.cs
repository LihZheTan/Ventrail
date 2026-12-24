using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Ventrail.Models;

namespace Ventrail.Services.Implementations;

/// <summary>One cell: the text shown to the user, and the key that decides whether it changed.</summary>
public readonly record struct TableCell(string Text, string Key)
{
    public TableCell(string text) : this(text, text) { }
}

/// <summary>One row: its number in the file (from 1) and its filled cells by column (from 1).</summary>
public sealed record TableRow(int Number, SortedDictionary<int, TableCell> Cells);

/// <summary>One sheet of a spreadsheet, or a whole CSV file (which has no sheet name).</summary>
public sealed record TableSheet(string Name, string Id, List<TableRow> Rows);

/// <summary>
/// Compares tables (Excel sheets and CSV files) cell by cell. Rows are lined up first, so adding one
/// row in the middle shows as one new row, not as every row below it changing. The same goes for
/// columns, using the heading row.
/// </summary>
public static class TableDiff
{
    private const int MaxHeading = 30;      // longer headings are left out of the cell labels
    private const int MaxCellText = 300;

    private sealed class Counts
    {
        public int Cells, RowsAdded, RowsRemoved, ColumnsAdded, ColumnsRemoved, SheetsAdded, SheetsRemoved, SheetsRenamed;
    }

    public static FileDiff Build(string filePath, string kind, List<TableSheet> before, List<TableSheet> after,
                                 string sameMessage, int maxLines)
    {
        var diff = new FileDiff { FilePath = filePath };
        var counts = new Counts();

        // A sheet is the same sheet if it has the same name, or else the same id (it was renamed).
        var oldLeft = new List<TableSheet>(before);
        var pairs = new List<(TableSheet? Old, TableSheet New)>();
        foreach (TableSheet sheet in after)
        {
            TableSheet? old = oldLeft.FirstOrDefault(s => s.Name == sheet.Name)
                ?? oldLeft.FirstOrDefault(s => s.Id == sheet.Id && after.All(n => n.Name != s.Name));
            pairs.Add((old, sheet));
            if (old != null)
            {
                oldLeft.Remove(old);
            }
        }

        foreach (var (old, sheet) in pairs)
        {
            if (old is null)
            {
                counts.SheetsAdded += sheet.Name.Length > 0 ? 1 : 0;
                AddWhole(diff, sheet, DiffLineKind.Added, sheet.Name.Length > 0 ? $"New sheet \"{sheet.Name}\"" : "New table");
                continue;
            }
            if (old.Name != sheet.Name)
            {
                counts.SheetsRenamed++;
                diff.Lines.Add(new DiffLine { Kind = DiffLineKind.Hunk, Text = $"Sheet \"{old.Name}\" was renamed to \"{sheet.Name}\"" });
            }
            CompareSheet(diff, old, sheet, counts);
        }
        foreach (TableSheet old in oldLeft)
        {
            counts.SheetsRemoved += old.Name.Length > 0 ? 1 : 0;
            AddWhole(diff, old, DiffLineKind.Removed, old.Name.Length > 0 ? $"Deleted sheet \"{old.Name}\"" : "Deleted table");
        }

        diff.LinesAdded = diff.Lines.Count(l => l.Kind == DiffLineKind.Added);
        diff.LinesRemoved = diff.Lines.Count(l => l.Kind == DiffLineKind.Removed);
        if (diff.Lines.Count == 0)
        {
            diff.Message = before.Concat(after).All(s => s.Rows.Count == 0) ? "There are no filled cells to compare." : sameMessage;
        }
        if (diff.Lines.Count > maxLines)
        {
            diff.Lines.RemoveRange(maxLines, diff.Lines.Count - maxLines);
            diff.IsTruncated = true;
        }
        diff.Note = $"{kind}: {Describe(counts)}";
        diff.ChangeText = diff.Lines.Count > 0 ? Describe(counts) : string.Empty;
        diff.ContentBefore = TextLength(before);
        diff.ContentAfter = TextLength(after);
        return diff;
    }

    private static long TextLength(List<TableSheet> sheets) =>
        sheets.Sum(s => s.Rows.Sum(r => r.Cells.Values.Sum(c => (long)c.Text.Length)));

    private static string Describe(Counts c)
    {
        var parts = new List<string>();
        void Say(int n, string one, string many, string what)
        {
            if (n > 0)
            {
                parts.Add($"{n} {(n == 1 ? one : many)} {what}");
            }
        }
        Say(c.Cells, "cell", "cells", "changed");
        Say(c.RowsAdded, "row", "rows", "added");
        Say(c.RowsRemoved, "row", "rows", "removed");
        Say(c.ColumnsAdded, "column", "columns", "added");
        Say(c.ColumnsRemoved, "column", "columns", "removed");
        Say(c.SheetsAdded, "sheet", "sheets", "added");
        Say(c.SheetsRemoved, "sheet", "sheets", "removed");
        Say(c.SheetsRenamed, "sheet", "sheets", "renamed");
        return parts.Count > 0 ? string.Join(", ", parts) : "compared cell by cell";
    }

    private static void AddWhole(FileDiff diff, TableSheet sheet, DiffLineKind kind, string title)
    {
        diff.Lines.Add(new DiffLine { Kind = DiffLineKind.Hunk, Text = title });
        foreach (TableRow row in sheet.Rows)
        {
            diff.Lines.Add(WholeRow(row, kind));
        }
    }

    private static DiffLine WholeRow(TableRow row, DiffLineKind kind) => new()
    {
        Kind = kind,
        Text = Shorten(string.Join(" | ", row.Cells.Values.Select(c => c.Text)), MaxCellText * 2),
        OldLineNumber = kind == DiffLineKind.Removed ? row.Number : null,
        NewLineNumber = kind == DiffLineKind.Added ? row.Number : null
    };

    private static void CompareSheet(FileDiff diff, TableSheet old, TableSheet sheet, Counts counts)
    {
        TableRow? oldHeading = HeadingRow(old), newHeading = HeadingRow(sheet);
        var (columnMap, removedColumns, addedColumns) = MatchColumns(old, oldHeading, newHeading);
        string place = sheet.Name.Length > 0 ? $"Sheet \"{sheet.Name}\", " : "";

        // Added and removed columns are one row each, not a change in every row of the table.
        if (removedColumns.Count + addedColumns.Count > 0)
        {
            diff.Lines.Add(new DiffLine { Kind = DiffLineKind.Hunk, Text = place.Length > 0 ? $"{place}columns" : "Columns" });
            foreach (int c in removedColumns)
            {
                diff.Lines.Add(new DiffLine { Kind = DiffLineKind.Removed, Text = ColumnText(old, c, oldHeading) });
            }
            foreach (int c in addedColumns)
            {
                diff.Lines.Add(new DiffLine { Kind = DiffLineKind.Added, Text = ColumnText(sheet, c, newHeading) });
            }
            counts.ColumnsRemoved += removedColumns.Count;
            counts.ColumnsAdded += addedColumns.Count;
        }

        // The cells to compare, with the old ones under their new column numbers.
        var oldCells = old.Rows.Select(r => r.Cells.Where(c => !removedColumns.Contains(c.Key))
            .ToDictionary(c => columnMap.TryGetValue(c.Key, out int to) ? to : c.Key, c => (Column: c.Key, Cell: c.Value))).ToList();
        var newCells = sheet.Rows.Select(r => r.Cells.Where(c => !addedColumns.Contains(c.Key))
            .ToDictionary(c => c.Key, c => c.Value)).ToList();

        bool Alike(int o, int n)
        {
            int same = newCells[n].Count(c => oldCells[o].TryGetValue(c.Key, out var was) && was.Cell.Key == c.Value.Key);
            return same > 0 && same * 2 >= Math.Max(oldCells[o].Count, newCells[n].Count);
        }

        var rows = SequenceAligner.Pair(
            oldCells.Select(r => RowKey(r.Select(c => (c.Key, c.Value.Cell.Key)))).ToList(),
            newCells.Select(r => RowKey(r.Select(c => (c.Key, c.Value.Key)))).ToList(), Alike);

        int lastRow = -10;
        void At(int row)
        {
            if (row != lastRow && row != lastRow + 1)
            {
                string text = $"{place}row {row}";
                diff.Lines.Add(new DiffLine { Kind = DiffLineKind.Hunk, Text = char.ToUpper(text[0]) + text[1..] });
            }
            lastRow = row;
        }

        foreach (var (o, n) in rows)
        {
            if (o < 0)
            {
                At(sheet.Rows[n].Number);
                diff.Lines.Add(WholeRow(sheet.Rows[n], DiffLineKind.Added));
                counts.RowsAdded++;
                continue;
            }
            if (n < 0)
            {
                At(old.Rows[o].Number);
                diff.Lines.Add(WholeRow(old.Rows[o], DiffLineKind.Removed));
                counts.RowsRemoved++;
                continue;
            }

            TableRow oldRow = old.Rows[o], newRow = sheet.Rows[n];
            foreach (int column in oldCells[o].Keys.Union(newCells[n].Keys).OrderBy(c => c))
            {
                bool had = oldCells[o].TryGetValue(column, out var was), has = newCells[n].TryGetValue(column, out var now);
                if (had && has && was.Cell.Key == now.Key)
                {
                    continue;
                }
                At(newRow.Number);
                counts.Cells++;
                if (had)
                {
                    diff.Lines.Add(new DiffLine { Kind = DiffLineKind.Removed, OldLineNumber = oldRow.Number,
                                                  Text = CellText(was.Column, oldRow, was.Cell, oldHeading) });
                }
                if (has)
                {
                    diff.Lines.Add(new DiffLine { Kind = DiffLineKind.Added, NewLineNumber = newRow.Number,
                                                  Text = CellText(column, newRow, now, newHeading) });
                }
            }
        }
    }

    private static string RowKey(IEnumerable<(int Column, string Key)> cells) =>
        string.Join('\u001f', cells.OrderBy(c => c.Column).Select(c => $"{c.Column}\u001e{c.Key}"));

    // "B4 (Score): 135"
    private static string CellText(int column, TableRow row, TableCell cell, TableRow? heading)
    {
        string name = heading != null && heading.Number < row.Number && heading.Cells.TryGetValue(column, out var h)
                      && h.Text.Length <= MaxHeading ? $" ({h.Text})" : "";
        return $"{ColumnName(column)}{row.Number}{name}: {Shorten(cell.Text, MaxCellText)}";
    }

    private static string ColumnText(TableSheet sheet, int column, TableRow? heading)
    {
        string name = heading != null && heading.Cells.TryGetValue(column, out var h) ? $" \"{Shorten(h.Text, MaxHeading)}\"" : "";
        int filled = sheet.Rows.Count(r => r.Number > (heading?.Number ?? 0) && r.Cells.ContainsKey(column));
        return $"Column {ColumnName(column)}{name}, {filled} filled {(filled == 1 ? "cell" : "cells")}";
    }

    private static string Shorten(string text, int max)
    {
        text = text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
        return text.Length <= max ? text : text[..max] + "…";
    }

    /// <summary>1 → A, 26 → Z, 27 → AA, as in Excel.</summary>
    public static string ColumnName(int column)
    {
        string name = "";
        for (; column > 0; column = (column - 1) / 26)
        {
            name = (char)('A' + (column - 1) % 26) + name;
        }
        return name;
    }

    // The first row with two or more cells, if at least half of them are words rather than numbers.
    private static TableRow? HeadingRow(TableSheet sheet)
    {
        TableRow? row = sheet.Rows.FirstOrDefault(r => r.Cells.Count >= 2);
        int words = row?.Cells.Values.Count(c => !double.TryParse(c.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out _)) ?? 0;
        return row != null && words * 2 >= row.Cells.Count ? row : null;
    }

    // Finds inserted and deleted columns from the headings. Without clear headings, columns stay in place.
    private static (Dictionary<int, int> Map, HashSet<int> Removed, HashSet<int> Added) MatchColumns(
        TableSheet oldSheet, TableRow? old, TableRow? now)
    {
        (Dictionary<int, int>, HashSet<int>, HashSet<int>) none = (new(), new(), new());
        if (old is null || now is null)
        {
            return none;
        }
        var oldColumns = old.Cells.ToList();
        var newColumns = now.Cells.ToList();
        var same = NotebookDiff.Lcs(oldColumns.Select(c => c.Value.Text).ToList(), newColumns.Select(c => c.Value.Text).ToList());
        if (oldColumns.Count == newColumns.Count && same.All(p => p.A == p.B)
            || same.Count * 2 < Math.Min(oldColumns.Count, newColumns.Count))
        {
            return none;
        }

        Dictionary<int, int> map = new();
        HashSet<int> removed = new(), added = new();
        int o = 0, n = 0;
        foreach (var (so, sn) in same.Append((oldColumns.Count, newColumns.Count)))
        {
            bool renamed = so - o == sn - n;   // as many as before: the headings were edited
            while (o < so || n < sn)
            {
                if (renamed)
                {
                    map[oldColumns[o++].Key] = newColumns[n++].Key;
                }
                else if (o < so)
                {
                    removed.Add(oldColumns[o++].Key);
                }
                else
                {
                    added.Add(newColumns[n++].Key);
                }
            }
            if (so < oldColumns.Count)
            {
                map[oldColumns[o++].Key] = newColumns[n++].Key;
            }
        }

        // A column with cells but no heading keeps its place. If a moved column would land on it,
        // don't guess: compare every column where it is.
        var targets = map.Values.ToHashSet();
        bool collides = oldSheet.Rows.SelectMany(r => r.Cells.Keys).Distinct()
            .Any(c => !map.ContainsKey(c) && !removed.Contains(c) && (targets.Contains(c) || added.Contains(c)));
        return collides ? none : (map, removed, added);
    }
}

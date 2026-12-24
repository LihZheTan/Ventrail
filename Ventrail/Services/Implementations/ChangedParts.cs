using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Ventrail.Models;

namespace Ventrail.Services.Implementations;

/// <summary>What a line or paragraph is, when working out which section a change is in.</summary>
public enum LineRole
{
    Body,
    Heading,
    Skip      // contents pages: they change by themselves when a page number moves
}

/// <summary>
/// Works out which sections of a document a comparison touches ("3.2 Data collection"), from the
/// nearest heading above each changed line. Used for suggested messages, so it only has to be a good
/// short description: the comparison itself still shows every change.
/// </summary>
public static class ChangedParts
{
    private const int MaxName = 40;

    /// <summary>
    /// Fills in the comparison's EditedParts, NewParts and RemovedParts. before and after are all the
    /// lines of each copy, in the order the comparison numbers them (from 1).
    /// </summary>
    public static void Fill(FileDiff diff, IReadOnlyList<(string Text, LineRole Role)> before, IReadOnlyList<(string Text, LineRole Role)> after)
    {
        int[] headingBefore = HeadingAbove(before), headingAfter = HeadingAbove(after);

        // Headings that appeared or disappeared. One that was only reworded or renumbered is both.
        var gone = Changed(diff, DiffLineKind.Removed, before);
        var fresh = Changed(diff, DiffLineKind.Added, after);
        var renamed = new Dictionary<int, int>();   // old heading -> new heading
        var renumbered = new HashSet<int>();        // new headings where only the number changed
        foreach (int g in gone.ToList())
        {
            int same = fresh.FindIndex(f => WithoutNumber(after[f].Text) == WithoutNumber(before[g].Text));
            int match = same >= 0 ? same : fresh.FindIndex(f => Alike(before[g].Text, after[f].Text));
            if (match >= 0)
            {
                renamed[g] = fresh[match];
                if (same >= 0)
                {
                    renumbered.Add(fresh[match]);
                }
                gone.Remove(g);
                fresh.RemoveAt(match);
            }
        }

        var edited = new List<string>();
        foreach (DiffLine line in diff.Lines)
        {
            bool isNew = line.Kind == DiffLineKind.Added;
            int at = ((isNew ? line.NewLineNumber : line.Kind == DiffLineKind.Removed ? line.OldLineNumber : null) ?? 0) - 1;
            var lines = isNew ? after : before;
            if (at < 0 || at >= lines.Count || lines[at].Role == LineRole.Skip)
            {
                continue;
            }

            int heading = (isNew ? headingAfter : headingBefore)[at];
            if (heading < 0 || (isNew ? fresh : gone).Contains(heading))
            {
                continue;   // before the first heading, or part of a section that is new or gone anyway
            }
            if (at == heading && (isNew ? renumbered.Contains(at) : renamed.ContainsKey(at)))
            {
                continue;   // a new number isn't an edit, and a new wording counts once, under its new name
            }
            string name = isNew ? after[heading].Text
                        : renamed.TryGetValue(heading, out int to) ? after[to].Text : before[heading].Text;
            edited.Add(Short(name));
        }

        diff.PartNoun = "section";
        diff.EditedParts = edited.Distinct().ToList();
        diff.NewParts = fresh.Select(f => Short(after[f].Text)).Distinct().ToList();
        diff.RemovedParts = gone.Select(g => Short(before[g].Text)).Distinct().ToList();
    }

    /// <summary>The lines of a Markdown file, with its "# headings" marked (not those inside code blocks).</summary>
    public static List<(string Text, LineRole Role)> ReadMarkdown(string text)
    {
        var lines = new List<(string, LineRole)>();
        bool inCode = false;
        foreach (string line in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (line.TrimStart().StartsWith("```"))
            {
                inCode = !inCode;
            }
            Match heading = Regex.Match(line, @"^ {0,3}#{1,6}\s+(.+?)\s*#*\s*$");
            lines.Add(!inCode && heading.Success ? (heading.Groups[1].Value, LineRole.Heading) : (line, LineRole.Body));
        }
        return lines;
    }

    private static List<int> Changed(FileDiff diff, DiffLineKind kind, IReadOnlyList<(string Text, LineRole Role)> lines) =>
        diff.Lines.Where(l => l.Kind == kind)
            .Select(l => ((kind == DiffLineKind.Added ? l.NewLineNumber : l.OldLineNumber) ?? 0) - 1)
            .Where(i => i >= 0 && i < lines.Count && lines[i].Role == LineRole.Heading && Short(lines[i].Text).Length > 0).ToList();

    // For each line, the index of the heading it is under (a heading is under itself; -1 = none yet).
    private static int[] HeadingAbove(IReadOnlyList<(string Text, LineRole Role)> lines)
    {
        var above = new int[lines.Count];
        int last = -1;
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].Role == LineRole.Heading && Short(lines[i].Text).Length > 0)
            {
                last = i;
            }
            above[i] = last;
        }
        return above;
    }

    private static string WithoutNumber(string heading) => Regex.Replace(heading.Trim(), @"^[\d.]+\s+", "").ToLowerInvariant();

    // The same heading, reworded: at least half of the words are in both.
    private static bool Alike(string a, string b)
    {
        var first = Regex.Split(WithoutNumber(a), @"\W+").Where(w => w.Length > 0).ToHashSet();
        var second = Regex.Split(WithoutNumber(b), @"\W+").Where(w => w.Length > 0).ToHashSet();
        return first.Intersect(second).Count() * 2 >= Math.Max(first.Count, second.Count) && first.Overlaps(second);
    }

    private static string Short(string heading)
    {
        string text = Regex.Replace(heading, @"\s+", " ").Trim();
        return text.Length <= MaxName ? text : text[..MaxName].TrimEnd() + "…";
    }
}

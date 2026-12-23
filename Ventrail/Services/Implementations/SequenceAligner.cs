using System;
using System.Collections.Generic;
using System.Linq;

namespace Ventrail.Services.Implementations;

/// <summary>
/// Lines up two lists (rows of a table, slides, sentences) to find what stayed the same and which
/// changed items belong together. Used by the spreadsheet, presentation and PDF comparisons.
/// </summary>
public static class SequenceAligner
{
    private const long ExactLimit = 1_000_000;   // up to about 1,000 x 1,000 items: exact comparison

    /// <summary>The pairs (index in a, index in b) that are the same, in order.</summary>
    public static List<(int A, int B)> Same(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        var pairs = new List<(int A, int B)>();
        Same(a, 0, a.Count, b, 0, b.Count, pairs);
        return pairs;
    }

    private static void Same(IReadOnlyList<string> a, int aStart, int aEnd,
                             IReadOnlyList<string> b, int bStart, int bEnd, List<(int A, int B)> pairs)
    {
        // Most of a file is usually unchanged: skip the equal start and end first.
        while (aStart < aEnd && bStart < bEnd && a[aStart] == b[bStart])
        {
            pairs.Add((aStart++, bStart++));
        }
        int tail = 0;
        while (aStart < aEnd - tail && bStart < bEnd - tail && a[aEnd - 1 - tail] == b[bEnd - 1 - tail])
        {
            tail++;
        }
        int aStop = aEnd - tail, bStop = bEnd - tail;

        if (aStart < aStop && bStart < bStop)
        {
            if ((long)(aStop - aStart) * (bStop - bStart) <= ExactLimit)
            {
                var middle = NotebookDiff.Lcs(Slice(a, aStart, aStop), Slice(b, bStart, bStop));
                pairs.AddRange(middle.Select(p => (p.A + aStart, p.B + bStart)));
            }
            else
            {
                // Too long to compare everything with everything: items found exactly once on both
                // sides are fixed points, and only the parts between them are compared.
                int i = aStart, j = bStart;
                foreach (var (x, y) in UniqueMatches(a, aStart, aStop, b, bStart, bStop))
                {
                    if (x < i || y < j)
                    {
                        continue;   // already matched while skipping an equal start
                    }
                    Same(a, i, x, b, j, y, pairs);
                    pairs.Add((x, y));
                    (i, j) = (x + 1, y + 1);
                }
                if (i > aStart || j > bStart)
                {
                    Same(a, i, aStop, b, j, bStop, pairs);
                }
            }
        }

        for (int k = tail; k > 0; k--)
        {
            pairs.Add((aEnd - k, bEnd - k));
        }
    }

    private static List<string> Slice(IReadOnlyList<string> list, int start, int end)
    {
        var part = new List<string>(end - start);
        for (int i = start; i < end; i++)
        {
            part.Add(list[i]);
        }
        return part;
    }

    // Items that appear once in each list, as the longest run of pairs that is in order on both sides.
    private static List<(int A, int B)> UniqueMatches(IReadOnlyList<string> a, int aStart, int aEnd,
                                                      IReadOnlyList<string> b, int bStart, int bEnd)
    {
        Dictionary<string, int> inA = OnceOnly(a, aStart, aEnd), inB = OnceOnly(b, bStart, bEnd);
        var matches = inA.Where(p => p.Value >= 0 && inB.TryGetValue(p.Key, out int at) && at >= 0)
                         .Select(p => (A: p.Value, B: inB[p.Key])).OrderBy(p => p.A).ToList();

        // Longest increasing run of B (patience sorting).
        var piles = new List<int>();
        var previous = new int[matches.Count];
        for (int i = 0; i < matches.Count; i++)
        {
            int low = 0, high = piles.Count;
            while (low < high)
            {
                int mid = (low + high) / 2;
                if (matches[piles[mid]].B < matches[i].B)
                {
                    low = mid + 1;
                }
                else
                {
                    high = mid;
                }
            }
            previous[i] = low > 0 ? piles[low - 1] : -1;
            if (low == piles.Count)
            {
                piles.Add(i);
            }
            else
            {
                piles[low] = i;
            }
        }

        var result = new List<(int A, int B)>();
        for (int at = piles.Count > 0 ? piles[^1] : -1; at >= 0; at = previous[at])
        {
            result.Add(matches[at]);
        }
        result.Reverse();
        return result;
    }

    // Where each item is, or -1 if it appears more than once.
    private static Dictionary<string, int> OnceOnly(IReadOnlyList<string> list, int start, int end)
    {
        var positions = new Dictionary<string, int>();
        for (int i = start; i < end; i++)
        {
            positions[list[i]] = positions.ContainsKey(list[i]) ? -1 : i;
        }
        return positions;
    }

    /// <summary>
    /// Both lists in order as (old, new) pairs: -1 for old means the item is new, -1 for new means it
    /// was removed. An item that was edited is paired with its old self when <paramref name="alike"/>
    /// says they are similar, or when the same number of items was replaced in that place.
    /// </summary>
    public static List<(int Old, int New)> Pair(IReadOnlyList<string> a, IReadOnlyList<string> b, Func<int, int, bool> alike)
    {
        var result = new List<(int, int)>();
        int o = 0, n = 0;
        foreach (var (so, sn) in Same(a, b).Append((a.Count, b.Count)))
        {
            int oldCount = so - o, newCount = sn - n;
            bool byPosition = oldCount == newCount || (long)oldCount * newCount > ExactLimit;
            while (o < so)
            {
                int match = -1;
                if (byPosition)
                {
                    match = n < sn ? n : -1;
                }
                else
                {
                    for (int k = n; k < sn && match < 0; k++)
                    {
                        match = alike(o, k) ? k : -1;
                    }
                }
                while (match >= 0 && n < match)
                {
                    result.Add((-1, n++));
                }
                result.Add((o++, match >= 0 ? n++ : -1));
            }
            while (n < sn)
            {
                result.Add((-1, n++));
            }
            if (so < a.Count)
            {
                result.Add((o++, n++));
            }
        }
        return result;
    }
}

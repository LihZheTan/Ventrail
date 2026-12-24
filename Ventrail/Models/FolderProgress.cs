using System;
using System.Collections.Generic;
using System.Linq;

namespace Ventrail.Models;

/// <summary>One day in the "this week" row of the progress card.</summary>
public record ProgressDay(string Letter, string Tip, bool IsSaved, bool IsToday);

/// <summary>A badge on the progress card. Unearned badges are shown faded, with how to earn them.</summary>
public record ProgressBadge(string Name, string HowTo, string Glyph, bool IsEarned)
{
    public string Tip => IsEarned ? $"Earned: {HowTo}" : $"Not yet: {HowTo}";
}

/// <summary>
/// How the open folder is doing: its level, streak, the days saved this week, and badges.
/// Everything is worked out from the saved versions, so there is nothing extra to store, and it is
/// right for folders tracked before this feature existed. It covers the folder, not one person:
/// versions received from another computer count too. Merges are left out, because Git makes them.
/// </summary>
public class FolderProgress
{
    // Versions needed for each level.
    private static readonly (int Versions, string Name)[] Levels =
    {
        (0, "Getting started"),
        (1, "Note taker"),
        (5, "Keeper"),
        (15, "Organiser"),
        (40, "Archivist"),
        (100, "Time traveller")
    };

    // Streaks worth a cheer (7 days in a row is a badge).
    private static readonly int[] StreakCheers = { 3, 14, 30, 50, 100 };

    public int Versions { get; private init; }

    /// <summary>Days in a row with a saved version. Still counts until today is over.</summary>
    public int StreakDays { get; private init; }

    public bool SavedToday { get; private init; }
    public int Level { get; private init; }
    public IReadOnlyList<ProgressDay> Week { get; private init; } = Array.Empty<ProgressDay>();
    public IReadOnlyList<ProgressBadge> Badges { get; private init; } = Array.Empty<ProgressBadge>();

    public string LevelName => Levels[Level].Name;
    public string LevelTitle => $"Level {Level + 1}: {LevelName}";
    private bool IsTopLevel => Level == Levels.Length - 1;

    /// <summary>How far to the next level, 0-100.</summary>
    public double LevelPercent
    {
        get
        {
            if (IsTopLevel)
            {
                return 100;
            }
            int from = Levels[Level].Versions, to = Levels[Level + 1].Versions;
            return 100.0 * (Versions - from) / (to - from);
        }
    }

    public string LevelText
    {
        get
        {
            string saved = $"{Count(Versions, "version")} saved";
            return IsTopLevel
                ? $"{saved}. That's the top level!"
                : $"{saved}, {Levels[Level + 1].Versions - Versions} more to reach {Levels[Level + 1].Name}";
        }
    }

    public string StreakText => StreakDays switch
    {
        0 => "No streak yet",
        1 => "1 day streak",
        _ => $"{StreakDays} day streak"
    };

    public string BadgeText => $"{Badges.Count(b => b.IsEarned)} of {Badges.Count} badges";

    private static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";

    /// <summary>Works out the progress from the folder's versions (in any order).</summary>
    public static FolderProgress From(IEnumerable<CommitNode> history, DateTime now)
    {
        var versions = history.Where(c => !c.IsMerge).ToList();
        DateTime today = now.Date;

        // A version dated in the future (another computer's clock is wrong) doesn't count for days.
        var days = versions.Select(c => c.Timestamp.Date).Where(d => d <= today).ToHashSet();

        int streak = 0;
        for (DateTime d = days.Contains(today) ? today : today.AddDays(-1); days.Contains(d); d = d.AddDays(-1))
        {
            streak++;
        }

        DateTime monday = MondayOf(today);
        var week = Enumerable.Range(0, 7).Select(i =>
        {
            DateTime d = monday.AddDays(i);
            bool saved = days.Contains(d);
            string what = saved ? "version saved" : d == today ? "nothing saved yet today" : d > today ? "still to come" : "no version";
            return new ProgressDay(d.DayOfWeek.ToString()[..1], $"{d.DayOfWeek}: {what}", saved, d == today);
        }).ToList();

        int level = Array.FindLastIndex(Levels, l => versions.Count >= l.Versions);
        bool steadyWeek = days.GroupBy(MondayOf).Any(g => g.Count() >= 3);
        bool oldFriend = days.Count > 0 && (days.Max() - days.Min()).TotalDays >= 30;

        var badges = new List<ProgressBadge>
        {
            new("First step", "save your first version", "\uE73E", versions.Count >= 1),
            new("Steady week", "save on 3 different days in one week", "\uE787", steadyWeek),
            new("Storyteller", "write a description for 5 versions", "\uE70F", versions.Count(c => c.HasDescription) >= 5),
            new("On a roll", "save 7 days in a row", "\uE945", LongestStreak(days) >= 7),
            new("Safe hands", "save 25 versions", "\uE74E", versions.Count >= 25),
            new("Old friend", "keep a folder's history going for 30 days", "\uE734", oldFriend)
        };

        return new FolderProgress
        {
            Versions = versions.Count,
            StreakDays = streak,
            SavedToday = days.Contains(today),
            Level = level,
            Week = week,
            Badges = badges
        };
    }

    private static DateTime MondayOf(DateTime day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    private static int LongestStreak(HashSet<DateTime> days)
    {
        int longest = 0;
        foreach (DateTime start in days.Where(d => !days.Contains(d.AddDays(-1))))
        {
            int length = 1;
            while (days.Contains(start.AddDays(length)))
            {
                length++;
            }
            longest = Math.Max(longest, length);
        }
        return longest;
    }

    /// <summary>
    /// What the guide cheers about after a save: a new badge, a new level or a streak.
    /// Null when nothing was reached, so most saves stay quiet.
    /// </summary>
    public static GuideTip? CelebrationFor(FolderProgress before, FolderProgress after)
    {
        var earned = after.Badges.Where(b => b.IsEarned && !before.Badges.Any(o => o.Name == b.Name && o.IsEarned)).ToList();
        bool levelUp = after.Level > before.Level;

        if (earned.Count > 0)
        {
            string names = string.Join(" and ", earned.Select(b => b.Name));
            string text = $"You earned it for this: {string.Join(", and ", earned.Select(b => b.HowTo))}."
                          + (levelUp ? $" You also reached level {after.Level + 1}, {after.LevelName}!" : string.Empty);
            return Cheer(earned.Count == 1 ? $"New badge: {names}" : $"New badges: {names}", text);
        }
        if (levelUp)
        {
            return Cheer($"Level {after.Level + 1}: {after.LevelName}!",
                $"This folder now has {Count(after.Versions, "version")} you can go back to. Keep it up!");
        }
        if (after.StreakDays > before.StreakDays && StreakCheers.Contains(after.StreakDays))
        {
            return Cheer($"{after.StreakDays} days in a row!", "You've saved a version every day. Your work is in good hands.");
        }
        return null;
    }

    private static GuideTip Cheer(string title, string text) =>
        new("progress", title, text, "ready", TipAction.OpenHome, "See progress");
}

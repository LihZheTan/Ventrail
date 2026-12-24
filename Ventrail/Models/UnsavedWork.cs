using System;

namespace Ventrail.Models;

/// <summary>
/// The work in the folder that isn't in a saved version yet, and the rules for when it is worth
/// reminding someone to save. Plain rules, so the reminder can always say why it appeared.
/// </summary>
/// <param name="Since">When these changes started (never earlier than the last saved version).</param>
/// <param name="LastEdit">When a file was last changed.</param>
/// <param name="Files">How many files changed.</param>
/// <param name="AmountChanged">Lines, paragraphs or cells changed, where Ventrail can compare them.</param>
public sealed record UnsavedWork(DateTime Since, DateTime LastEdit, int Files, int AmountChanged)
{
    public static readonly TimeSpan LongTime = TimeSpan.FromHours(1);       // unsaved this long: worth a reminder
    public static readonly TimeSpan VeryLongTime = TimeSpan.FromHours(3);   // ...even in the middle of working
    public static readonly TimeSpan Pause = TimeSpan.FromMinutes(5);        // no edits for this long: a good moment
    public const int ManyFiles = 10;
    public const int ManyChanges = 150;

    /// <summary>Why this work should be saved soon, in one sentence, or null if there is no hurry.</summary>
    public string? Reason(DateTime now)
    {
        TimeSpan age = now - Since;
        if (age >= LongTime)
        {
            return $"Your changes have gone unsaved {HowLong(age, now)}.";
        }
        if (Files >= ManyFiles)
        {
            return $"You've changed a lot since your last version: {Files} files.";
        }
        return AmountChanged >= ManyChanges ? "You've changed a lot of text since your last version." : null;
    }

    /// <summary>
    /// True if now is a good moment to remind: the work is worth saving, something was edited since
    /// the last version (files left out on purpose don't count), and the user has paused. openedAt keeps it
    /// from popping up as soon as a folder is opened; after a reminder it stays quiet for an hour.
    /// </summary>
    public bool ShouldRemind(DateTime now, DateTime openedAt, DateTime? lastVersion, DateTime? lastReminder)
    {
        if (Reason(now) is null || now - openedAt < Pause)
        {
            return false;
        }
        if (LastEdit <= (lastVersion ?? openedAt) || (lastReminder is { } r && (LastEdit <= r || now - r < LongTime)))
        {
            return false;
        }
        return now - LastEdit >= Pause || now - Since >= VeryLongTime;
    }

    private string HowLong(TimeSpan age, DateTime now)
    {
        int days = (now.Date - Since.Date).Days;
        if (days >= 2)
        {
            return $"for {days} days";
        }
        if (days == 1)
        {
            return "since yesterday";
        }
        int hours = (int)Math.Round(age.TotalHours);
        return hours <= 1 ? "for about an hour" : $"for about {hours} hours";
    }
}

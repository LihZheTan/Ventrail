namespace Ventrail.Models;

/// <summary>
/// How Ventrail behaves, chosen on the Settings page and remembered between sessions.
/// (The light/dark theme is remembered separately by ThemeManager.)
/// </summary>
public class AppSettings
{
    /// <summary>The welcome tour was taken or skipped, so it isn't offered again at startup.</summary>
    public bool HasSeenTour { get; set; }

    /// <summary>Open the most recent repository when Ventrail starts.</summary>
    public bool ReopenLastRepository { get; set; }

    /// <summary>Ask before deleting on the Files page (items go to the Recycle Bin either way).</summary>
    public bool ConfirmBeforeDelete { get; set; } = true;

    /// <summary>Show the descriptions that appear when the mouse rests on a button.</summary>
    public bool ShowHoverTips { get; set; } = true;

    /// <summary>How long notifications stay in the corner, in seconds (errors stay 3 seconds longer).</summary>
    public int NotificationSeconds { get; set; } = 4;

    public AppSettings Copy() => (AppSettings)MemberwiseClone();
}

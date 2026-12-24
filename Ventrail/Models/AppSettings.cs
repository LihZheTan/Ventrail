using System.Collections.Generic;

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

    /// <summary>The guide character gives a short tip the first time something happens.</summary>
    public bool ShowGuideTips { get; set; } = true;

    /// <summary>Show the progress card on Home and the guide's cheers for badges, levels and streaks.</summary>
    public bool ShowProgress { get; set; } = true;

    /// <summary>Remind to save when a lot is unsaved, and point out changes that may be mistakes.</summary>
    public bool ShowWorkAlerts { get; set; } = true;

    /// <summary>Tips already shown (each appears once), e.g. "first-save".</summary>
    public List<string> SeenTips { get; set; } = new();

    public AppSettings Copy()
    {
        var copy = (AppSettings)MemberwiseClone();
        copy.SeenTips = new List<string>(SeenTips);
        return copy;
    }
}

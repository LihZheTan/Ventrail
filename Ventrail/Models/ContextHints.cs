namespace Ventrail.Models;

/// <summary>What the "What next?" card on Home suggests, based on the state of the open folder.</summary>
public enum NextStepKind
{
    OpenFolder,      // nothing open, nothing recent
    ReopenRecent,    // nothing open, but a folder was used before
    CheckChange,     // a change that may be a mistake (a document lost most of its text ...)
    SaveChanges,     // files changed since the last version
    FirstSave,       // files waiting, and no version saved yet
    GetUpdates,      // a paired computer has newer versions of this folder
    AddFiles,        // folder open but empty: nothing to save
    AllSaved         // nothing to do
}

/// <summary>One suggestion for the Home page: a title, a sentence, and the button that does it.</summary>
public record NextStep(NextStepKind Kind, string Title, string Text, string ActionText, string Glyph)
{
    /// <summary>"All saved" is good news, shown in green; the rest are things to do.</summary>
    public bool IsGoodNews => Kind == NextStepKind.AllSaved;
}

/// <summary>What a tip's button does (most tips only have "Got it").</summary>
public enum TipAction
{
    None,
    OpenHistory,
    OpenChanges,
    OpenHome
}

/// <summary>
/// A one-time tip from the guide character, shown the first time something happens.
/// Pose is the picture name in Assets/Mascot (see TourStep).
/// </summary>
public record GuideTip(string Id, string Title, string Text, string Pose, TipAction Action = TipAction.None, string ActionText = "")
{
    public bool HasAction => Action != TipAction.None;
    public string PoseImage => $"pack://application:,,,/Ventrail;component/Assets/Mascot/{Pose}.png";
}

namespace Ventrail.ViewModels;

/// <summary>Which button closed a three-button dialog.</summary>
public enum DialogAnswer
{
    Confirm,
    Alternative,
    Cancel
}

/// <summary>Colour/icon of a toast notification.</summary>
public enum ToastKind
{
    Info,
    Success,
    Error
}

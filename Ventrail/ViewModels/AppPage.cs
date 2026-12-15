namespace Ventrail.ViewModels;

/// <summary>The pages reachable from the left navigation rail.</summary>
public enum AppPage
{
    Welcome,
    Staging,
    History,
    Files,      // file management: new folder, rename, move, delete
    Network,
    Summary,    // Session Summary, shown from the Exit button
    Settings    // app behaviour and the welcome tour
}

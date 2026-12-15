namespace Ventrail.Models;

/// <summary>
/// One card of the welcome tour. Target names the part of the window the card points at
/// (set on that element with TourTarget.Name in XAML); empty = a card in the middle of the window.
/// Pose is the guide character's picture for this card: Assets/Mascot/{Pose}.png.
/// </summary>
public record TourStep(string Target, string Title, string Text, string Pose)
{
    /// <summary>Full pack URI of the pose picture, so it resolves from any binding.</summary>
    public string PoseImage => $"pack://application:,,,/Ventrail;component/Assets/Mascot/{Pose}.png";
}

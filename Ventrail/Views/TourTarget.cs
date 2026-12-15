using System.Windows;
using System.Windows.Media;

namespace Ventrail.Views;

/// <summary>
/// Marks a part of the window that the welcome tour can point at:
///     &lt;RadioButton views:TourTarget.Name="history" .../&gt;
/// The tour step with Target = "history" then highlights that element.
/// </summary>
public static class TourTarget
{
    public static readonly DependencyProperty NameProperty = DependencyProperty.RegisterAttached(
        "Name", typeof(string), typeof(TourTarget), new PropertyMetadata(string.Empty));

    public static string GetName(DependencyObject element) => (string)element.GetValue(NameProperty);
    public static void SetName(DependencyObject element, string value) => element.SetValue(NameProperty, value);

    /// <summary>The visible element marked with this name under root, or null.</summary>
    public static FrameworkElement? Find(DependencyObject root, string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement fe && fe.IsVisible && GetName(fe) == name)
            {
                return fe;
            }
            if (child is UIElement { IsVisible: false })
            {
                continue;
            }
            if (Find(child, name) is { } found)
            {
                return found;
            }
        }
        return null;
    }
}

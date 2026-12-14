using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Ventrail.Models;
using Ventrail.ViewModels;

namespace Ventrail.Views.Pages;

/// <summary>
/// View only: content comes from data binding to MainDashboardViewModel. A TreeView's selection
/// can't be bound, so the two handlers below pass it to the ViewModel.
/// </summary>
public partial class FilesView : UserControl
{
    public FilesView()
    {
        InitializeComponent();
    }

    private void Tree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (DataContext is MainDashboardViewModel vm)
        {
            vm.SelectedNode = e.NewValue as FolderNode;
        }
    }

    // Right-click selects the item under the mouse first, so the menu acts on what was clicked.
    private void Tree_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (ItemUnder(e.OriginalSource) is TreeViewItem item)
        {
            item.IsSelected = true;
            item.Focus();
        }
    }

    // Double-click: a file opens in its usual app; a folder opens or closes in the tree
    // (the TreeView's own behaviour, so it is left alone). The arrow is not a double-click target.
    private void Tree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || IsOnExpander(e.OriginalSource))
        {
            return;
        }
        if (ItemUnder(e.OriginalSource) is { DataContext: FolderNode { IsFolder: false } } item
            && DataContext is MainDashboardViewModel vm)
        {
            item.IsSelected = true;
            if (vm.OpenNodeCommand.CanExecute(null))
            {
                vm.OpenNodeCommand.Execute(null);
            }
            e.Handled = true;
        }
    }

    private static TreeViewItem? ItemUnder(object source)
    {
        var current = source as DependencyObject;
        while (current != null && current is not TreeViewItem)
        {
            current = ParentOf(current);
        }
        return current as TreeViewItem;
    }

    private static bool IsOnExpander(object source)
    {
        for (var current = source as DependencyObject; current != null && current is not TreeViewItem; current = ParentOf(current))
        {
            if (current is ToggleButton)
            {
                return true;
            }
        }
        return false;
    }

    private static DependencyObject? ParentOf(DependencyObject d) =>
        d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
}

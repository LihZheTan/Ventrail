using System.ComponentModel;
using System.Windows;
using Ventrail.Themes;
using Ventrail.ViewModels;

namespace Ventrail.Views;

/// <summary>
/// View only (MVVM): the window gets its ViewModel from App.xaml.cs through DataContext, and
/// everything on screen comes from data binding. The few handlers here are purely visual.
/// </summary>
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is INotifyPropertyChanged vm)
            {
                vm.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(MainDashboardViewModel.CurrentTheme))
                    {
                        UpdateThemeButton();
                    }
                };
            }

            UpdateThemeButton();
        };
    }

    // The sidebar's theme button flips between light and dark; right-click it for "Match Windows".
    private void ToggleTheme_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainDashboardViewModel vm)
        {
            vm.CurrentTheme = ThemeManager.IsDark ? AppTheme.Light : AppTheme.Dark;
        }
    }

    // Shows where a click takes you: "Light mode" with a sun while dark, "Dark mode" with a moon while light.
    private void UpdateThemeButton()
    {
        ThemeIcon.Text = ThemeManager.IsDark ? "" : "";
        ThemeLabel.Text = ThemeManager.IsDark ? "Light mode" : "Dark mode";
    }

    // When the dialog asks for a name, put the cursor in the box with the name selected, ready to
    // type over. For "report.docx" only "report" is selected, so the file type stays unless changed.
    private void DialogInputBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            Dispatcher.BeginInvoke(() =>
            {
                DialogInputBox.Focus();
                string text = DialogInputBox.Text;
                int dot = text.LastIndexOf('.');
                DialogInputBox.Select(0, dot > 0 ? dot : text.Length);
            }, System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    // Choosing something in the repository drop-down closes it.
    private void ClosePopup_Click(object sender, RoutedEventArgs e)
    {
        RepoToggle.IsChecked = false;
    }
}

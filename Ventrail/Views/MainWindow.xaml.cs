using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Ventrail.Themes;
using Ventrail.ViewModels;

namespace Ventrail.Views;

/// <summary>
/// View only (MVVM): the window gets its ViewModel from App.xaml.cs through DataContext, and
/// everything on screen comes from data binding. The few handlers here are purely visual
/// (including placing the welcome tour's highlight and card, which depends on where things are drawn).
/// </summary>
public partial class MainWindow : Window
{
    private const double CardTopRoom = 54;   // space above the tour card for the guide's head (see XAML)

    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is INotifyPropertyChanged vm)
            {
                vm.PropertyChanged += (_, args) =>
                {
                    switch (args.PropertyName)
                    {
                        case nameof(MainDashboardViewModel.CurrentTheme):
                            UpdateThemeButton();
                            break;
                        case nameof(MainDashboardViewModel.IsTourOpen):
                        case nameof(MainDashboardViewModel.TourIndex):
                            Dispatcher.BeginInvoke(() => PlaceTour(animate: true), DispatcherPriority.Loaded);
                            break;
                        case nameof(MainDashboardViewModel.IsTourOfferOpen):
                            Dispatcher.BeginInvoke(() => TourStartButton.Focus(), DispatcherPriority.Input);
                            break;
                    }
                };
            }
            if (e.NewValue is MainDashboardViewModel main)
            {
                main.AttentionNeeded += (_, _) => TaskbarFlash.Show(this);
            }

            UpdateThemeButton();
        };
        SizeChanged += (_, _) => PlaceTour(animate: false);
        Activated += (_, _) => ViewModel?.OnWindowActivated();   // back from another program: check the folder
        PreviewKeyDown += Tour_PreviewKeyDown;
    }

    private MainDashboardViewModel? ViewModel => DataContext as MainDashboardViewModel;

    // The sidebar's theme button flips between light and dark; right-click it for "Match Windows".
    private void ToggleTheme_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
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
            }, DispatcherPriority.Input);
        }
    }

    // Choosing something in the repository drop-down closes it.
    private void ClosePopup_Click(object sender, RoutedEventArgs e)
    {
        RepoToggle.IsChecked = false;
    }

    // ===================== Welcome tour =====================

    // Right arrow / Enter = next, Left arrow = back (Esc is the window's Cancel key binding).
    private void Tour_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { IsTourOpen: true } vm)
        {
            return;
        }
        if (e.Key is Key.Right or Key.Enter or Key.Space)
        {
            vm.NextTourStepCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Left)
        {
            vm.PreviousTourStepCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Tab)
        {
            e.Handled = true;   // keep the keyboard inside the tour card
        }
    }

    /// <summary>
    /// Dims the window except the element the current step is about, rings it, and puts the card
    /// beside it with the arrow pointing at it. A step with no target gets a centred card.
    /// </summary>
    private void PlaceTour(bool animate)
    {
        if (ViewModel is not { IsTourOpen: true } vm || TourLayer.ActualWidth <= 0)
        {
            return;
        }

        double w = TourLayer.ActualWidth, h = TourLayer.ActualHeight;
        var whole = new RectangleGeometry(new Rect(0, 0, w, h));
        TourCard.Measure(new Size(TourCard.Width, double.PositiveInfinity));
        double cardW = TourCard.Width, cardH = TourCard.DesiredSize.Height;

        var target = TourTarget.Find(this, vm.CurrentTourStep.Target);
        Rect r = Rect.Empty;
        if (target is not null)
        {
            try
            {
                // The element and the tour layer are siblings in the window, so go through their shared parent.
                r = target.TransformToVisual(TourLayer).TransformBounds(new Rect(target.RenderSize));
                r.Inflate(4, 4);
            }
            catch (InvalidOperationException)
            {
                target = null;   // not in this window's tree right now: show the card in the middle
            }
        }

        if (target is null)
        {
            // Introduction (or the element isn't on screen): everything dimmed, card in the middle.
            TourShade.Data = whole;
            TourRing.Visibility = Visibility.Collapsed;
            TourPointer.Visibility = Visibility.Collapsed;
            Canvas.SetLeft(TourCard, Math.Max(12, (w - cardW) / 2));
            Canvas.SetTop(TourCard, Math.Max(12, (h - cardH) / 2));
        }
        else
        {
            TourShade.Data = new CombinedGeometry(GeometryCombineMode.Exclude, whole, new RectangleGeometry(r, 10, 10));
            TourRing.Visibility = Visibility.Visible;
            Canvas.SetLeft(TourRing, r.Left);
            Canvas.SetTop(TourRing, r.Top);
            TourRing.Width = r.Width;
            TourRing.Height = r.Height;

            // Beside the element (right if there's room, else left), lined up with its middle.
            bool right = r.Right + 18 + cardW <= w - 12 || r.Left - 18 - cardW < 12;
            double left = right ? r.Right + 18 : r.Left - 18 - cardW;
            double centre = r.Top + r.Height / 2;
            double top = Math.Clamp(centre - CardTopRoom - 60, 12 - CardTopRoom / 2, Math.Max(12, h - cardH - 12));
            Canvas.SetLeft(TourCard, Math.Clamp(left, 12, Math.Max(12, w - cardW - 12)));
            Canvas.SetTop(TourCard, top);

            double arrowY = Math.Clamp(centre - top - 10, CardTopRoom + 14, cardH - 34);
            TourPointer.Visibility = Visibility.Visible;
            TourPointer.HorizontalAlignment = right ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            TourPointer.Margin = right ? new Thickness(-9, arrowY, 0, 0) : new Thickness(0, arrowY, -9, 0);
            TourPointer.RenderTransformOrigin = new Point(0.5, 0.5);
            TourPointer.RenderTransform = right ? Transform.Identity : new ScaleTransform(-1, 1);
        }

        if (animate)
        {
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180));
            var slide = new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            var move = new TranslateTransform();
            TourCard.RenderTransform = move;
            TourCard.BeginAnimation(OpacityProperty, fade);
            move.BeginAnimation(TranslateTransform.YProperty, slide);
            TourNextButton.Focus();
        }
    }
}

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ventrail.Models;

namespace Ventrail.ViewModels;

/// <summary>
/// Everything that tells the user what is happening.
///  - Toast notifications (success / error / info), auto-hiding.
///  - A reusable in-app confirm dialog (firewall permission, restore, exit).
///  - Progress for long operations (opening a folder, the commit progress screen).
///  - Session statistics and the activity log for the Session Summary page.
/// Kept in its own file (partial class) so the main ViewModel stays focused on version control.
/// </summary>
public partial class MainDashboardViewModel
{
    // ===================== Toasts =====================

    [ObservableProperty] private bool _isToastVisible;
    [ObservableProperty] private string _toastMessage = string.Empty;
    [ObservableProperty] private ToastKind _toastKind = ToastKind.Info;

    private CancellationTokenSource? _toastTimer;

    /// <summary>
    /// Shows a small notification in the corner that hides itself after a few seconds.
    /// The time is scaled by the "Notifications stay for" setting (4 seconds = as written).
    /// </summary>
    public async void ShowToast(string message, ToastKind kind = ToastKind.Info, int seconds = 4)
    {
        _toastTimer?.Cancel();
        var timer = _toastTimer = new CancellationTokenSource();

        ToastMessage = message;
        ToastKind = kind;
        IsToastVisible = true;

        double shown = seconds * NotificationSeconds / 4.0;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(kind == ToastKind.Error ? shown + 3 : shown), timer.Token);
            IsToastVisible = false;
        }
        catch (TaskCanceledException)
        {
            // A newer toast replaced this one.
        }
    }

    [RelayCommand]
    private void DismissToast()
    {
        _toastTimer?.Cancel();
        IsToastVisible = false;
    }

    // ===================== Confirm dialog =====================

    [ObservableProperty] private bool _isDialogOpen;
    [ObservableProperty] private string _dialogTitle = string.Empty;
    [ObservableProperty] private string _dialogMessage = string.Empty;
    [ObservableProperty] private string _dialogConfirmText = "OK";
    [ObservableProperty] private string _dialogCancelText = "Cancel";
    [ObservableProperty] private string _dialogIcon = "";   // info

    // A pairing code shown large in the dialog ("123 456"); empty for other dialogs.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDialogCode))]
    private string _dialogCode = string.Empty;

    public bool HasDialogCode => DialogCode.Length > 0;

    private TaskCompletionSource<bool>? _dialogResult;

    /// <summary>
    /// Opens the in-app dialog and waits for the user's answer (true = confirm).
    /// Used like: if (!await AskAsync(...)) return;
    /// The dialog closes by itself (answer false) if cancel fires, e.g. when the other computer
    /// stops a pairing first.
    /// </summary>
    public Task<bool> AskAsync(string title, string message, string confirmText, string cancelText,
                               string icon = "", string code = "",
                               CancellationToken cancel = default)
    {
        _dialogResult?.TrySetResult(false);   // close any dialog that was still open
        var result = _dialogResult = new TaskCompletionSource<bool>();

        DialogTitle = title;
        DialogMessage = message;
        DialogConfirmText = confirmText;
        DialogCancelText = cancelText;
        DialogAltText = string.Empty;   // AskWithAlternativeAsync sets it after this call
        _dialogAltChosen = false;
        DialogIcon = icon;
        DialogCode = code;
        IsDialogInputVisible = false;   // AskForTextAsync / AskToChooseAsync turn these on after this call
        DialogInput = string.Empty;
        DialogChoices.Clear();
        DialogChoice = null;
        OnPropertyChanged(nameof(HasDialogChoices));
        IsDialogOpen = true;
        if (cancel.CanBeCanceled)
        {
            var context = SynchronizationContext.Current;
            cancel.Register(() =>
            {
                void Close()
                {
                    if (_dialogResult == result)
                    {
                        CloseDialog(false);
                    }
                }
                if (context is null)
                {
                    Close();
                }
                else
                {
                    context.Post(_ => Close(), null);
                }
            });
        }

        return result.Task;
    }

    // ---- text box and list in the dialog (Files page: names and "Move to...") ----

    [ObservableProperty] private bool _isDialogInputVisible;
    [ObservableProperty] private string _dialogInput = string.Empty;

    public ObservableCollection<string> DialogChoices { get; } = new();
    [ObservableProperty] private string? _dialogChoice;
    public bool HasDialogChoices => DialogChoices.Count > 0;

    /// <summary>Asks for a name. Returns the trimmed text, or null if the user cancelled.</summary>
    public async Task<string?> AskForTextAsync(string title, string message, string initialText,
                                               string confirmText, string icon = "")
    {
        var answer = AskAsync(title, message, confirmText, "Cancel", icon);
        DialogInput = initialText;
        IsDialogInputVisible = true;
        return await answer ? DialogInput.Trim() : null;
    }

    /// <summary>Asks the user to pick one item from a list. Returns it, or null if cancelled.</summary>
    public async Task<string?> AskToChooseAsync(string title, string message, IEnumerable<string> choices,
                                                string confirmText, string icon = "")
    {
        var answer = AskAsync(title, message, confirmText, "Cancel", icon);
        foreach (string c in choices)
        {
            DialogChoices.Add(c);
        }
        OnPropertyChanged(nameof(HasDialogChoices));
        DialogChoice = DialogChoices.FirstOrDefault();
        bool ok = await answer;
        string? choice = DialogChoice;
        DialogChoices.Clear();
        OnPropertyChanged(nameof(HasDialogChoices));
        return ok ? choice : null;
    }

    // ---- a third button, for "do this other thing instead" (e.g. Save first / Replace / Cancel) ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDialogAlt))]
    private string _dialogAltText = string.Empty;

    public bool HasDialogAlt => DialogAltText.Length > 0;

    private bool _dialogAltChosen;

    /// <summary>
    /// A dialog with three answers: the main button (Confirm), a second choice (Alternative),
    /// and Cancel (also Esc).
    /// </summary>
    public async Task<DialogAnswer> AskWithAlternativeAsync(string title, string message, string confirmText,
                                                            string alternativeText, string cancelText, string icon = "")
    {
        var answer = AskAsync(title, message, confirmText, cancelText, icon);
        DialogAltText = alternativeText;
        bool ok = await answer;
        bool alt = _dialogAltChosen;
        DialogAltText = string.Empty;
        return ok ? DialogAnswer.Confirm : alt ? DialogAnswer.Alternative : DialogAnswer.Cancel;
    }

    [RelayCommand]
    private void ChooseDialogAlternative()
    {
        _dialogAltChosen = true;
        CloseDialog(false);
    }

    [RelayCommand]
    private void ConfirmDialog()
    {
        CloseDialog(true);
    }

    // Also bound to Esc: ends the tour, or closes the full-size comparison when no dialog is open.
    [RelayCommand]
    private void CancelDialog()
    {
        if (IsTourOpen)
        {
            EndTour();
        }
        else if (IsTourOfferOpen)
        {
            SkipTourOffer();
        }
        else if (IsDialogOpen)
        {
            CloseDialog(false);
        }
        else
        {
            IsDiffOpen = false;
        }
    }

    private void CloseDialog(bool result)
    {
        IsDialogOpen = false;
        DialogCode = string.Empty;
        _dialogResult?.TrySetResult(result);
    }

    // ===================== Progress =====================

    // Spinner overlay while a folder is being opened and scanned.
    [ObservableProperty] private bool _isLoadingRepository;

    // Full-screen "Saving your version..." progress screen.
    [ObservableProperty] private bool _isCommitting;
    [ObservableProperty] private double _commitProgress;           // 0-100
    [ObservableProperty] private string _commitProgressText = string.Empty;

    // ===================== Session summary =====================

    public ObservableCollection<ActivityEntry> ActivityLog { get; } = new();

    [ObservableProperty] private int _sessionCommits;
    [ObservableProperty] private int _sessionFilesSaved;
    [ObservableProperty] private int _sessionTransfers;          // downloads from peers this session
    [ObservableProperty] private long _sessionBytesShared;       // bytes received + sent this session

    public string SessionSharedDisplay => SessionBytesShared switch
    {
        < 1024 * 1024 => $"{SessionBytesShared / 1024.0:F0} KB",
        < 1024L * 1024 * 1024 => $"{SessionBytesShared / (1024.0 * 1024):F0} MB",
        _ => $"{SessionBytesShared / (1024.0 * 1024 * 1024):F1} GB"
    };

    partial void OnSessionBytesSharedChanged(long value) => OnPropertyChanged(nameof(SessionSharedDisplay));

    // Oldest first, so the log reads top to bottom.
    private void LogActivity(string text)
    {
        ActivityLog.Add(new ActivityEntry { Text = text });
        OnPropertyChanged(nameof(HasActivity));
    }

    public bool HasActivity => ActivityLog.Count > 0;

    /// <summary>Exit button: show the Session Summary first instead of closing straight away.</summary>
    [RelayCommand]
    private void ShowSessionSummary()
    {
        CurrentPage = AppPage.Summary;
    }

    /// <summary>"Continue Workflow" on the summary goes back to the start.</summary>
    [RelayCommand]
    private void ContinueWorkflow()
    {
        CurrentPage = HasRepo ? AppPage.Staging : AppPage.Welcome;
    }

    /// <summary>"Exit Application": warn about ticked-but-unsaved files, then close.</summary>
    [RelayCommand]
    private async Task ExitApplicationAsync()
    {
        if (StagedCount > 0 && !await AskAsync(
                "Leave without saving?",
                $"{StagedCount} ticked file(s) have not been saved as a version yet. " +
                "They stay on your disk, but the version won't be created.",
                "Exit anyway", "Stay", ""))
        {
            return;
        }

        System.Windows.Application.Current?.Shutdown();
    }
}

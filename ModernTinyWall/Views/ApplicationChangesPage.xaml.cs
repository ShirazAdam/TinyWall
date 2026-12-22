using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ModernTinyWall.Models;
using ModernTinyWall.Services;
using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace ModernTinyWall.Views;

public sealed partial class ApplicationChangesPage : Page
{
    private readonly ApplicationChangeMonitor _monitor = App.Services.GetRequiredService<ApplicationChangeMonitor>();
    private bool _loading;

    public ApplicationChangesPage()
    {
        InitializeComponent();
        Loaded += Page_Loaded;
        Unloaded += Page_Unloaded;
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        _monitor.Changed += Monitor_Changed;
        _monitor.ReviewRequested += Monitor_Changed;
        _monitor.TryConsumeReviewRequest();
        await LoadAsync();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        _monitor.Changed -= Monitor_Changed;
        _monitor.ReviewRequested -= Monitor_Changed;
    }

    private void Monitor_Changed() => DispatcherQueue.TryEnqueue(() =>
    {
        _monitor.TryConsumeReviewRequest();
        _ = LoadAsync();
    });

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private async Task LoadAsync()
    {
        if (_loading)
            return;
        _loading = true;
        try
        {
            var records = await Task.Run(_monitor.GetRecords);
            var rows = ApplicationChangeRow.Build(records, _monitor.GetUnverified());
            ChangesList.ItemsSource = rows;
            EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowStatus();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Application identities could not be read: {ex}");
            ChangesList.ItemsSource = Array.Empty<ApplicationChangeRow>();
            Show(InfoBarSeverity.Error, "Kept identities could not be read",
                $"{ex.Message} Nothing is reported as changed. Clear the kept identities to start again.");
        }
        finally
        {
            _loading = false;
            UpdateButtons();
        }
    }

    private void ShowStatus()
    {
        if (_monitor.Problem is { } problem)
            Show(InfoBarSeverity.Warning, "Applications could not be checked", problem);
        else if (!_monitor.IsEnabled)
            Show(InfoBarSeverity.Informational, "Change notifications are off",
                "Turn on connection history and \"Notify when an application with an exception changes\" in Options. Until then, no identities are kept or compared.");
        else
            StatusBar.IsOpen = false;
    }

    private void Show(InfoBarSeverity severity, string title, string message)
    {
        StatusBar.Severity = severity;
        StatusBar.Title = title;
        StatusBar.Message = message;
        StatusBar.IsOpen = true;
    }

    private void ChangesList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void UpdateButtons() =>
        MarkReviewedButton.IsEnabled = ChangesList.SelectedItem is ApplicationChangeRow { CanMarkReviewed: true };

    private async void MarkReviewed_Click(object sender, RoutedEventArgs e)
    {
        if (ChangesList.SelectedItem is not ApplicationChangeRow { Record: { } record, CanMarkReviewed: true })
            return;
        try
        {
            var reviewed = await Task.Run(() => _monitor.MarkReviewed(record));
            await LoadAsync();
            if (!reviewed)
                Show(InfoBarSeverity.Warning, "Not marked as reviewed",
                    "The application's identity changed again since this list was shown. Review the refreshed entry.");
        }
        catch (Exception ex)
        {
            Show(InfoBarSeverity.Error, "Could not mark as reviewed", ex.Message);
        }
    }

    private void OpenExceptions_Click(object sender, RoutedEventArgs e)
    {
        if (App.MainWindow is MainWindow window)
            window.OpenPage(typeof(ExceptionsPage));
    }

    private void OpenOptions_Click(object sender, RoutedEventArgs e)
    {
        if (App.MainWindow is MainWindow window)
            window.OpenPage(typeof(OptionsPage));
    }

    private async void Clear_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Clear kept application identities?",
            Content = "This removes every kept signature and hash. If change notifications stay on, each application's current file becomes its new known identity the next time it is observed, so changes made before then will not be reported. Firewall rules are not changed.",
            PrimaryButtonText = "Clear",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary)
            return;
        try
        {
            await _monitor.ClearAsync();
            await LoadAsync();
            Show(InfoBarSeverity.Success, "Cleared", "All kept application identities were removed.");
        }
        catch (Exception ex)
        {
            Show(InfoBarSeverity.Error, "Could not clear kept identities", ex.Message);
        }
    }

    private static Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
    {
        var completion = new TaskCompletionSource<ContentDialogResult>();
        var operation = dialog.ShowAsync();
        operation.Completed = (asyncInfo, _) =>
        {
            try
            {
                completion.TrySetResult(asyncInfo.GetResults());
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        };
        return completion.Task;
    }
}

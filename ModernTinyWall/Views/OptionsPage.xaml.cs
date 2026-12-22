using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Extensions.DependencyInjection;
using ModernTinyWall.Services;
using System;
using System.Linq;
using System.Threading.Tasks;
using WinRT.Interop;

namespace ModernTinyWall.Views;

public sealed partial class OptionsPage : Page
{
    private readonly IOptionsService _optionsService = new OptionsService();
    private ModernTinyWallOptions? _savedHistoryOptions;
    private bool _isLoading;

    public OptionsPage()
    {
        InitializeComponent();
        Loaded += OptionsPage_Loaded;
    }

    private async void OptionsPage_Loaded(object sender, RoutedEventArgs e)
    {
        _isLoading = true;
        try
        {
            var options = await _optionsService.LoadAsync();
            MinimiseToTraySwitch.IsOn = options.MinimiseToTray;
            CloseToTraySwitch.IsOn = options.CloseToTray;
            ProtectionCardSwitch.IsOn = options.ShowProtectionCard;
            ConnectionsCardSwitch.IsOn = options.ShowConnectionsCard;
            BlockedTrafficCardSwitch.IsOn = options.ShowBlockedTrafficCard;
            _savedHistoryOptions = options;
            ShowHistorySettings(options);
            ShowHistoryExclusions(options);
            ShowFirstObservedSnooze();
        }
        catch (Exception ex)
        {
            OptionsStatus.IsOpen = true;
            OptionsStatus.Severity = InfoBarSeverity.Error;
            OptionsStatus.Title = "Could not load options";
            OptionsStatus.Message = ex.Message;
        }
        finally
        {
            _isLoading = false;
        }
    }

    private async void OptionsSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading)
            return;

        await SaveOptionsAsync();
    }

    private void TerminateButton_Click(object sender, RoutedEventArgs e)
    {
        if (App.MainWindow is MainWindow mainWindow)
            mainWindow.TerminateApplication();
    }

    private async Task SaveOptionsAsync()
    {
        var minimiseToTray = MinimiseToTraySwitch.IsOn;
        var closeToTray = CloseToTraySwitch.IsOn;
        var showProtectionCard = ProtectionCardSwitch.IsOn;
        var showConnectionsCard = ConnectionsCardSwitch.IsOn;
        var showBlockedTrafficCard = BlockedTrafficCardSwitch.IsOn;
        var collectConnectionHistory = CollectHistorySwitch.IsOn;
        var collectInTray = CollectHistoryInTraySwitch.IsOn;
        CollectHistoryInTraySwitch.IsEnabled = collectConnectionHistory;
        var notifyFirstObserved = NotifyFirstObservedSwitch.IsOn;
        NotifyFirstObservedSwitch.IsEnabled = collectConnectionHistory;
        var notifyApplicationChanges = NotifyApplicationChangesSwitch.IsOn;
        NotifyApplicationChangesSwitch.IsEnabled = collectConnectionHistory;
        var retentionDays = (HistoryRetentionBox.SelectedItem as ComboBoxItem)?.Tag is string days
            && int.TryParse(days, out var parsedDays) ? parsedDays : 30;
        try
        {
            await SaveOptionsAndConfigureHistoryAsync(options => options with
            {
                MinimiseToTray = minimiseToTray,
                CloseToTray = closeToTray,
                ShowProtectionCard = showProtectionCard,
                ShowConnectionsCard = showConnectionsCard,
                ShowBlockedTrafficCard = showBlockedTrafficCard,
                CollectConnectionHistory = collectConnectionHistory,
                CollectConnectionHistoryInTray = collectInTray,
                ConnectionHistoryRetentionDays = retentionDays,
                NotifyFirstObservedActivity = notifyFirstObserved,
                NotifyApplicationChanges = notifyApplicationChanges
            });
            OptionsStatus.IsOpen = false;
        }
        catch (Exception ex)
        {
            if (_savedHistoryOptions is { } saved)
            {
                _isLoading = true;
                ShowHistorySettings(saved);
                _isLoading = false;
            }
            OptionsStatus.IsOpen = true;
            OptionsStatus.Severity = InfoBarSeverity.Error;
            OptionsStatus.Title = "Could not save options";
            OptionsStatus.Message = $"The new collection settings were not applied. {ex.Message}";
        }
    }

    private async Task<ModernTinyWallOptions> SaveOptionsAndConfigureHistoryAsync(Func<ModernTinyWallOptions, ModernTinyWallOptions> update)
    {
        await _optionsService.UpdateAsync(update);
        var options = await _optionsService.LoadAsync();
        App.Services.GetRequiredService<ConnectionHistoryService>().Configure(options);
        App.Services.GetRequiredService<FirstObservedNotificationQueue>().Configure(options, DateTimeOffset.Now);
        App.Services.GetRequiredService<ApplicationChangeMonitor>().Configure(options);
        _savedHistoryOptions = options;
        ShowFirstObservedSnooze();
        return options;
    }

    private void ShowFirstObservedSnooze()
    {
        var until = App.Services.GetRequiredService<FirstObservedNotificationQueue>().GetSnoozedUntil(DateTimeOffset.Now);
        FirstObservedSnoozeStatus.Text = until is { } snoozed
            ? $"Activity notifications (first observed and application changes) are snoozed until {snoozed.ToLocalTime():g}. Applications observed meanwhile are listed in Activity history or on the Application changes page but not announced later."
            : string.Empty;
        ResumeFirstObservedButton.IsEnabled = until is not null;
    }

    private async void SnoozeFirstObserved_Click(object sender, RoutedEventArgs e) =>
        await SetFirstObservedSnoozeAsync(DateTimeOffset.Now.AddHours(1));

    private async void SnoozeFirstObservedLong_Click(object sender, RoutedEventArgs e) =>
        await SetFirstObservedSnoozeAsync(DateTimeOffset.Now.AddHours(8));

    private async void ResumeFirstObserved_Click(object sender, RoutedEventArgs e) =>
        await SetFirstObservedSnoozeAsync(null);

    private async Task SetFirstObservedSnoozeAsync(DateTimeOffset? until)
    {
        try
        {
            await SaveOptionsAndConfigureHistoryAsync(options => options with { FirstObservedNotificationsSnoozedUntil = until });
            OptionsStatus.IsOpen = false;
        }
        catch (Exception ex)
        {
            OptionsStatus.IsOpen = true;
            OptionsStatus.Severity = InfoBarSeverity.Error;
            OptionsStatus.Title = "Could not change notification snooze";
            OptionsStatus.Message = ex.Message;
        }
    }

    private void ShowHistorySettings(ModernTinyWallOptions options)
    {
        CollectHistorySwitch.IsOn = options.CollectConnectionHistory;
        CollectHistoryInTraySwitch.IsOn = options.CollectConnectionHistoryInTray;
        CollectHistoryInTraySwitch.IsEnabled = options.CollectConnectionHistory;
        NotifyFirstObservedSwitch.IsOn = options.NotifyFirstObservedActivity;
        NotifyFirstObservedSwitch.IsEnabled = options.CollectConnectionHistory;
        NotifyApplicationChangesSwitch.IsOn = options.NotifyApplicationChanges;
        NotifyApplicationChangesSwitch.IsEnabled = options.CollectConnectionHistory;
        HistoryRetentionBox.SelectedIndex = options.ConnectionHistoryRetentionDays switch
        {
            <= 7 => 0,
            <= 30 => 1,
            _ => 2
        };
    }

    private void ShowHistoryExclusions(ModernTinyWallOptions options) =>
        HistoryExclusionList.ItemsSource = ConnectionHistoryService.NormaliseExclusions(options.ConnectionHistoryExcludedPaths);

    private void BrowseHistoryExclusion_Click(object sender, RoutedEventArgs e)
    {
        if (App.MainWindow is { } window &&
            FilePickerService.PickExecutable(WindowNative.GetWindowHandle(window), "Choose an executable to exclude") is { } path)
            ExcludedPathBox.Text = path;
    }

    private async void AddHistoryExclusion_Click(object sender, RoutedEventArgs e)
    {
        if (ConnectionHistoryService.NormaliseExecutablePath(ExcludedPathBox.Text) is not { } path)
        {
            ShowExclusionError("Enter a full executable path, such as C:\\Apps\\Example.exe.");
            return;
        }
        if (await UpdateExclusionsAsync(paths => [.. paths, path]))
            ExcludedPathBox.Text = string.Empty;
    }

    private async void RemoveHistoryExclusion_Click(object sender, RoutedEventArgs e)
    {
        if (HistoryExclusionList.SelectedItem is not string path)
        {
            ShowExclusionError("Select an executable path to remove.");
            return;
        }
        await UpdateExclusionsAsync(paths => paths.Where(entry =>
            !string.Equals(entry, path, StringComparison.OrdinalIgnoreCase)).ToArray());
    }

    private async Task<bool> UpdateExclusionsAsync(Func<string[], string[]> update)
    {
        try
        {
            var options = await SaveOptionsAndConfigureHistoryAsync(options => options with
            {
                ConnectionHistoryExcludedPaths = ConnectionHistoryService.NormaliseExclusions(
                    update(ConnectionHistoryService.NormaliseExclusions(options.ConnectionHistoryExcludedPaths)))
            });
            ShowHistoryExclusions(options);
            OptionsStatus.IsOpen = false;
            return true;
        }
        catch (Exception ex)
        {
            ShowExclusionError(ex.Message);
            return false;
        }
    }

    private void ShowExclusionError(string message)
    {
        OptionsStatus.Severity = InfoBarSeverity.Error;
        OptionsStatus.Title = "Could not update history exclusions";
        OptionsStatus.Message = message;
        OptionsStatus.IsOpen = true;
    }

    private async void HistoryRetention_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isLoading)
            await SaveOptionsAsync();
    }

    private async void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Clear connection history?",
            Content = "This permanently removes the stored connection history records.",
            PrimaryButtonText = "Clear history",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary)
            return;

        try
        {
            await App.Services.GetRequiredService<ConnectionHistoryService>().ClearAsync();
            OptionsStatus.IsOpen = false;
        }
        catch (Exception ex)
        {
            OptionsStatus.IsOpen = true;
            OptionsStatus.Severity = InfoBarSeverity.Error;
            OptionsStatus.Title = "Could not clear history";
            OptionsStatus.Message = ex.Message;
        }
    }

    private async void ResetWindowSize_Click(object sender, RoutedEventArgs e)
    {
        if (App.MainWindow is not MainWindow mainWindow)
            return;

        try
        {
            await mainWindow.ResetWindowSizeAsync();
            OptionsStatus.IsOpen = true;
            OptionsStatus.Severity = InfoBarSeverity.Success;
            OptionsStatus.Title = "Window size reset";
            OptionsStatus.Message = "The window has returned to its default size.";
        }
        catch (Exception ex)
        {
            OptionsStatus.IsOpen = true;
            OptionsStatus.Severity = InfoBarSeverity.Error;
            OptionsStatus.Title = "Could not reset window size";
            OptionsStatus.Message = ex.Message;
        }
    }

    private void GettingStarted_Click(object sender, RoutedEventArgs e)
    {
        if (App.MainWindow is MainWindow mainWindow)
            _ = mainWindow.ShowGettingStartedAsync();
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

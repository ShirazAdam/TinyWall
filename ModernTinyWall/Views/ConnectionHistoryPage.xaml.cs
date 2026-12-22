using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ModernTinyWall.Services;
using ModernTinyWall.Models;
using ModernTinyWall.ViewModels;
using System;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ModernTinyWall.Views;

public sealed partial class ConnectionHistoryPage : Page
{
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly ConnectionHistoryService _historyService = App.Services.GetRequiredService<ConnectionHistoryService>();
    private readonly FirstObservedNotificationQueue _firstObservedQueue = App.Services.GetRequiredService<FirstObservedNotificationQueue>();
    private bool _isShowingFirstObserved;
    internal ConnectionHistoryPageViewModel ViewModel { get; } =
        new(App.Services.GetRequiredService<ConnectionHistoryService>());

    public ConnectionHistoryPage()
    {
        InitializeComponent();
        HistoryList.Configure("history",
            TableColumn.Text<ConnectionHistoryEntry>("name", "Application", 300, row => row.Application),
            TableColumn.Text<ConnectionHistoryEntry>("protocol", "Protocol", 90, row => row.Protocol),
            TableColumn.Text<ConnectionHistoryEntry>("local", "Local endpoint", 220, row => row.LocalEndpoint),
            TableColumn.Text<ConnectionHistoryEntry>("remote", "Remote endpoint", 220, row => row.RemoteEndpoint),
            TableColumn.Text<ConnectionHistoryEntry>("state", "State", 120, row => row.State),
            TableColumn.Value<ConnectionHistoryEntry, DateTimeOffset>("firstSeen", "First seen", 160, row => row.FirstSeen),
            TableColumn.Value<ConnectionHistoryEntry, DateTimeOffset>("lastSeen", "Last seen", 160, row => row.LastSeen));
        HistoryList.EnableGrouping(groupName: TableGrouping.WithoutProcessId);
        HistoryList.EnableFileInformation(item =>
        {
            var row = (ConnectionHistoryEntry)item;
            return new ApplicationFileTarget(row.Application, "", "Sampled history does not retain an executable path. Current file information cannot be inferred from the application name.");
        });
        Loaded += Page_Loaded;
        Unloaded += Page_Unloaded;
        _searchTimer.Tick += SearchTimer_Tick;
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        _historyService.CoverageChanged += HistoryCoverageChanged;
        _firstObservedQueue.Changed += FirstObservedChanged;
        _firstObservedQueue.ReviewRequested += FirstObservedReviewRequested;
        UpdateHistoryCoverage();
        UpdateFirstObservedButton();
        if (_firstObservedQueue.TryConsumeReviewRequest())
            _ = ShowFirstObservedReviewAsync();
        await ViewModel.RefreshAsync();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        _historyService.CoverageChanged -= HistoryCoverageChanged;
        _firstObservedQueue.Changed -= FirstObservedChanged;
        _firstObservedQueue.ReviewRequested -= FirstObservedReviewRequested;
        _searchTimer.Stop();
    }

    private void FirstObservedChanged() => DispatcherQueue.TryEnqueue(UpdateFirstObservedButton);

    private void FirstObservedReviewRequested() => DispatcherQueue.TryEnqueue(() =>
    {
        if (IsLoaded && _firstObservedQueue.TryConsumeReviewRequest())
            _ = ShowFirstObservedReviewAsync();
    });

    private void UpdateFirstObservedButton()
    {
        var count = _firstObservedQueue.GetReviewItems().Count;
        FirstObservedButton.Content = count == 0 ? "First observed" : $"First observed ({count:N0})";
    }

    private void FirstObserved_Click(object sender, RoutedEventArgs e) => _ = ShowFirstObservedReviewAsync();

    private async Task ShowFirstObservedReviewAsync()
    {
        if (_isShowingFirstObserved)
            return;
        _isShowingFirstObserved = true;
        try
        {
            var items = _firstObservedQueue.GetReviewItems();
            var list = new ListView
            {
                MaxHeight = 280,
                SelectionMode = ListViewSelectionMode.Single,
                ItemsSource = items.Select(FormatFirstObserved).ToArray()
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(list, "Applications first observed in activity history");
            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(new TextBlock
            {
                Text = "These applications had no earlier record in this PC's retained activity history when they were sampled. " +
                       "That means first observed since tracking started, within the retention period. It does not mean the application is new " +
                       "to this PC, and it is not a sign of risk by itself. Activity between samples, while tracking was paused or Modern TinyWall " +
                       "was closed, or before history was cleared or pruned is unknown. Only observations with a full executable path are compared; " +
                       "blocked attempts and applications identified only by name are not reported. Firewall rules and decisions are unchanged. " +
                       "This list is held in memory and is cleared when Modern TinyWall exits or history is cleared.",
                TextWrapping = TextWrapping.Wrap
            });
            if (items.Count == 0)
                panel.Children.Add(new TextBlock { Text = "Nothing has been first observed during this run.", TextWrapping = TextWrapping.Wrap });
            else
                panel.Children.Add(list);
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "First observed network activity",
                Content = new ScrollViewer { Content = panel, MaxHeight = 520 },
                PrimaryButtonText = items.Count == 0 ? string.Empty : "Show selected in history",
                SecondaryButtonText = "Snooze notifications for 1 hour",
                CloseButtonText = "Close",
                DefaultButton = ContentDialogButton.Close
            };
            var result = await ShowDialogAsync(dialog);
            if (result == ContentDialogResult.Primary && list.SelectedIndex is >= 0 and var index && index < items.Count)
                await ViewModel.ShowApplicationAsync(items[index].ExecutablePath);
            else if (result == ContentDialogResult.Secondary)
                await SnoozeFirstObservedAsync(TimeSpan.FromHours(1));
        }
        catch (Exception ex)
        {
            ViewModel.SetStatus($"Could not show first observed activity: {ex.Message}");
        }
        finally
        {
            _isShowingFirstObserved = false;
        }
    }

    private static string FormatFirstObserved(FirstObservedActivity activity)
    {
        var text = $"{activity.FileName}\n{activity.ExecutablePath}\nFirst observed {activity.ObservedAt.ToLocalTime():g}: " +
            $"{activity.Protocol} {activity.State}" +
            (string.IsNullOrWhiteSpace(activity.Direction) ? string.Empty : $" ({activity.Direction})") +
            $", remote {activity.RemoteEndpoint}";
        if (activity.CoverageGapPossible)
            text += "\nObserved after tracking started or resumed, or after a detected gap, so earlier activity may have been missed.";
        return text;
    }

    private async Task SnoozeFirstObservedAsync(TimeSpan duration)
    {
        try
        {
            var optionsService = new OptionsService();
            var until = DateTimeOffset.Now + duration;
            await optionsService.UpdateAsync(options => options with { FirstObservedNotificationsSnoozedUntil = until });
            var reloaded = await optionsService.LoadAsync();
            _firstObservedQueue.Configure(reloaded, DateTimeOffset.Now);
            App.Services.GetRequiredService<ApplicationChangeMonitor>().Configure(reloaded);
            ViewModel.SetStatus($"First observed notifications snoozed until {until:t}.");
        }
        catch (Exception ex)
        {
            ViewModel.SetStatus($"Could not snooze notifications: {ex.Message}");
        }
    }

    private void HistoryCoverageChanged() => DispatcherQueue.TryEnqueue(UpdateHistoryCoverage);

    private void UpdateHistoryCoverage() => HistoryCoverage.Text = _historyService.GetCoverageText();

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private async void SearchTimer_Tick(object? sender, object e)
    {
        _searchTimer.Stop();
        await ViewModel.RefreshAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await ViewModel.RefreshAsync();

    private async void Timeline_Click(object sender, RoutedEventArgs e)
    {
        if (HistoryList.SelectedItem is ConnectionHistoryEntry entry)
            await ViewModel.ShowApplicationAsync(entry.Application);
        else
            await ShowDialogAsync(new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Application timeline",
                Content = "Select a connection first.",
                CloseButtonText = "Close"
            });
    }

    private async void AllApplications_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.ShowApplicationAsync(null);

    private async void BlockedDigest_Click(object sender, RoutedEventArgs e)
    {
        string text;
        try
        {
            var history = await App.Services.GetRequiredService<ConnectionHistoryService>().GetEntriesAsync();
            var groups = ConnectionHistorySummary.BlockedByApplication(history);
            var summary = new StringBuilder("Sampled blocked connection records, grouped by application. These are not counts of firewall events or unique attempts; history is opt-in and incomplete.\n\n");
            if (groups.Count == 0)
                summary.Append("No blocked connection records are available.");
            else
                foreach (var group in groups.Take(10))
                    summary.AppendLine($"{group.Application}: {group.ObservedConnections:N0} records; last seen {group.LastSeen.ToLocalTime():g}");
            if (groups.Count > 10)
                summary.AppendLine($"\nShowing 10 of {groups.Count:N0} applications.");
            text = summary.ToString();
        }
        catch (Exception ex)
        {
            text = $"Could not read the blocked activity digest: {ex.Message}";
        }

        await ShowDialogAsync(new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Blocked activity digest",
            Content = new ScrollViewer
            {
                Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
                MaxHeight = 480
            },
            CloseButtonText = "Close"
        });
    }

    private async void Clear_Click(object sender, RoutedEventArgs e)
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
        if (await ShowDialogAsync(dialog) == ContentDialogResult.Primary)
            await ViewModel.ClearAsync();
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

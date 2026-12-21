using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using ModernTinyWall.Services;
using ModernTinyWall.Models;
using ModernTinyWall.TinyWall;
using ModernTinyWall.ViewModels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using WinRT.Interop;

namespace ModernTinyWall.Views;

public sealed partial class DataUsagePage : Page
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly DataUsageBudgetMonitor _budgetMonitor = App.Services.GetRequiredService<DataUsageBudgetMonitor>();
    private readonly IOptionsService _optionsService = new OptionsService();
    private bool _isShowingBudgets;
    private bool _loaded;
    private bool _windowVisible = true;
    private MainWindow? _mainWindow;
    internal DataUsagePageViewModel ViewModel { get; } = new();

    public DataUsagePage()
    {
        InitializeComponent();
        UsageTable.Configure("dataUsage",
            TableColumn.Text<DataUsageRow>("name", "Application", 300, row => row.Application),
            TableColumn.Value<DataUsageRow, long>("total", "Total", 140, row => row.TotalBytes),
            TableColumn.Value<DataUsageRow, long>("internetReceived", "Internet incoming", 170, row => row.InternetReceivedBytes),
            TableColumn.Value<DataUsageRow, long>("internetSent", "Internet outgoing", 170, row => row.InternetSentBytes),
            TableColumn.Value<DataUsageRow, long>("localReceived", "Local incoming", 160, row => row.LocalReceivedBytes),
            TableColumn.Value<DataUsageRow, long>("localSent", "Local outgoing", 160, row => row.LocalSentBytes));
        UsageTable.EnableGrouping(item => (item as DataUsageRow)?.ApplicationPath);
        UsageTable.EnableFileInformation(item =>
        {
            var row = (DataUsageRow)item;
            return new ApplicationFileTarget(row.Application, row.ApplicationPath);
        });
        Loaded += Page_Loaded;
        Unloaded += Page_Unloaded;
        _timer.Tick += Timer_Tick;
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        _loaded = true;
        _budgetMonitor.StatusChanged += BudgetMonitor_StatusChanged;
        UpdateBudgetSummary();
        _mainWindow = App.MainWindow as MainWindow;
        if (_mainWindow is not null)
        {
            _mainWindow.WindowVisibilityChanged += MainWindow_WindowVisibilityChanged;
            _windowVisible = _mainWindow.IsWindowVisible;
        }

        UpdateRefreshState();
        if (_windowVisible)
            await ViewModel.RefreshAsync();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        _loaded = false;
        _budgetMonitor.StatusChanged -= BudgetMonitor_StatusChanged;
        if (_mainWindow is not null)
        {
            _mainWindow.WindowVisibilityChanged -= MainWindow_WindowVisibilityChanged;
            _mainWindow = null;
        }

        UpdateRefreshState();
    }

    private async void MainWindow_WindowVisibilityChanged(bool isVisible)
    {
        _windowVisible = isVisible;
        UpdateRefreshState();
        if (_loaded && isVisible && !ViewModel.IsRefreshing)
            await ViewModel.RefreshAsync();
    }

    private void UpdateRefreshState()
    {
        if (_loaded && _windowVisible)
            _timer.Start();
        else
            _timer.Stop();
    }

    private async void Timer_Tick(object? sender, object e)
    {
        if (_loaded && _windowVisible && !ViewModel.IsRefreshing)
            await ViewModel.RefreshAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.RefreshAsync();
    }

    private async void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        var path = FilePickerService.PickSaveCsvFile(
            WindowNative.GetWindowHandle(App.MainWindow), "Export data usage", "Modern-TinyWall-data-usage.csv");
        if (path is null)
            return;

        try
        {
            await File.WriteAllTextAsync(path, ViewModel.CreateCsv(UsageTable.OrderedItems.OfType<DataUsageRow>()), new UTF8Encoding(false));
            ViewModel.SetExportStatus($"Exported filtered data usage to {path}.");
        }
        catch (Exception ex)
        {
            ViewModel.SetExportStatus($"Could not export data usage: {ex.Message}");
        }
    }

    private async void PeriodPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox { SelectedIndex: >= 0 and <= 3 } picker)
            return;
        ViewModel.Period = (DataUsagePeriod)picker.SelectedIndex;
        if (_loaded)
            await ViewModel.RefreshAsync();
    }

    private void BudgetMonitor_StatusChanged() => DispatcherQueue.TryEnqueue(UpdateBudgetSummary);

    private void UpdateBudgetSummary()
    {
        var statuses = _budgetMonitor.Statuses;
        if (statuses.Count == 0)
        {
            BudgetSummary.Text = string.Empty;
            return;
        }
        var reached = statuses.Count(status => status.Reached);
        var unavailable = statuses.Count(status => status.UsedBytes is null);
        BudgetSummary.Text = $"Budget alerts: {statuses.Count:N0} configured, {reached:N0} reached" +
            (unavailable > 0 ? $", {unavailable:N0} unavailable" : string.Empty) +
            (_budgetMonitor.LastChecked is { } checkedAt ? $". Last checked {checkedAt.LocalDateTime:t}." : ".");
    }

    private async void BudgetAlerts_Click(object sender, RoutedEventArgs e)
    {
        if (_isShowingBudgets)
            return;
        _isShowingBudgets = true;
        try
        {
            while (await ShowBudgetDialogAsync())
                _budgetMonitor.RequestEvaluation();
            _budgetMonitor.RequestEvaluation();
        }
        catch (Exception ex)
        {
            ViewModel.SetExportStatus($"Could not update budget alerts: {ex.Message}");
        }
        finally
        {
            _isShowingBudgets = false;
        }
    }

    /// <summary>Shows the budget editor once. Returns true when it should be shown again after a change.</summary>
    private async Task<bool> ShowBudgetDialogAsync()
    {
        var options = await _optionsService.LoadAsync();
        var budgets = DataUsageBudgets.Validate(options.DataUsageBudgets);
        var statuses = _budgetMonitor.Statuses.ToDictionary(status => status.Budget.Id);
        var panel = new StackPanel { Spacing = 10, MinWidth = 460 };
        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = "Budgets compare the TinyWall service's recorded TCP/UDP totals with your limits about once a minute while Modern TinyWall " +
                   "is running, including in the notification area. Alert only: nothing is blocked or throttled. Today is the local calendar day " +
                   "and resets at local midnight. The 30-day budget is rolling (today and the previous 29 local days), not a calendar month, because " +
                   "the service does not provide month-to-date totals. Totals start when tracking began and exclude other protocols, packet headers, " +
                   "lost events and times the service was not recording, so they usually undercount (loopback traffic can count twice as local) and are not your provider's measurement. " +
                   "Application budgets match the exact executable path; shared hosts such as svchost.exe are combined. Each budget alerts once per " +
                   "period; a rolling budget alerts again only after dropping below 90% of its limit. If the service's usage history restarts, alerts re-arm."
        });
        var notifications = new ToggleSwitch
        {
            Header = "Show budget notifications",
            IsOn = options.DataUsageBudgetNotificationsEnabled,
            OnContent = "On",
            OffContent = "Off (statuses are still shown here)"
        };
        panel.Children.Add(notifications);
        var list = new ListView
        {
            MaxHeight = 220,
            SelectionMode = ListViewSelectionMode.Single,
            ItemsSource = budgets.Select(budget => statuses.TryGetValue(budget.Id, out var status)
                ? status.Text : $"{budget.Description}. Not checked yet.").ToArray()
        };
        AutomationProperties.SetName(list, "Data usage budgets");
        panel.Children.Add(budgets.Count == 0
            ? new TextBlock { Text = "No budgets are configured." }
            : list);

        panel.Children.Add(new TextBlock { Text = "New budget", Style = (Style)Application.Current.Resources["SectionTitleStyle"] });
        var scope = new ComboBox { Header = "Applies to", ItemsSource = new[] { "All applications", "One application" }, SelectedIndex = 0, MinWidth = 220 };
        var path = new TextBox { PlaceholderText = "Full executable path", IsEnabled = false };
        AutomationProperties.SetName(path, "Executable path for the budget");
        var browse = new Button { Content = "Browse", IsEnabled = false };
        browse.Click += (_, _) =>
        {
            if (App.MainWindow is { } window &&
                FilePickerService.PickExecutable(WindowNative.GetWindowHandle(window), "Choose an application for the budget") is { } picked)
                path.Text = picked;
        };
        scope.SelectionChanged += (_, _) => path.IsEnabled = browse.IsEnabled = scope.SelectedIndex == 1;
        var pathRow = new Grid { ColumnSpacing = 8 };
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(browse, 1);
        pathRow.Children.Add(path);
        pathRow.Children.Add(browse);
        var period = new ComboBox { Header = "Period", ItemsSource = new[] { "Today (local calendar day)", "Rolling 30 days" }, SelectedIndex = 0, MinWidth = 220 };
        var traffic = new ComboBox { Header = "Count", ItemsSource = new[] { "Internet traffic only", "Internet and local traffic" }, SelectedIndex = 0, MinWidth = 220 };
        var amount = new NumberBox { Header = "Limit", Minimum = 0, Value = 1, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, MinWidth = 140 };
        var unit = new ComboBox { Header = "Unit", ItemsSource = new[] { "MiB", "GiB" }, SelectedIndex = 1, VerticalAlignment = VerticalAlignment.Bottom };
        var limitRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        limitRow.Children.Add(amount);
        limitRow.Children.Add(unit);
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"] };
        foreach (var element in new UIElement[] { scope, pathRow, period, traffic, limitRow, error })
            panel.Children.Add(element);

        DataUsageBudget? added = null;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Data usage budget alerts",
            Content = new ScrollViewer { Content = panel, MaxHeight = 560 },
            PrimaryButtonText = "Add budget",
            SecondaryButtonText = budgets.Count == 0 ? string.Empty : "Remove selected",
            CloseButtonText = "Done",
            DefaultButton = ContentDialogButton.Close
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            var problem = DataUsageBudgets.TryCreate(scope.SelectedIndex == 1 ? path.Text : null, period.SelectedIndex, traffic.SelectedIndex,
                amount.Value, unit.SelectedIndex, budgets, out added);
            if (problem is not null)
            {
                error.Text = problem;
                args.Cancel = true;
            }
        };
        dialog.SecondaryButtonClick += (_, args) =>
        {
            if (list.SelectedIndex < 0)
            {
                error.Text = "Select a budget to remove.";
                args.Cancel = true;
            }
        };

        var result = await ShowDialogAsync(dialog);
        var removedId = result == ContentDialogResult.Secondary && list.SelectedIndex >= 0 && list.SelectedIndex < budgets.Count
            ? budgets[list.SelectedIndex].Id : (Guid?)null;
        var notificationsEnabled = notifications.IsOn;
        await _optionsService.UpdateAsync(current =>
        {
            var currentBudgets = DataUsageBudgets.Validate(current.DataUsageBudgets)
                .Where(budget => budget.Id != removedId).Select(budget => budget.ToStored());
            if (result == ContentDialogResult.Primary && added is not null)
                currentBudgets = currentBudgets.Append(added);
            var stored = DataUsageBudgets.Validate(currentBudgets).Select(budget => budget.ToStored()).ToArray();
            return current with
            {
                DataUsageBudgets = stored,
                DataUsageBudgetAlerts = (current.DataUsageBudgetAlerts ?? []).OfType<DataUsageBudgetAlert>()
                    .Where(alert => stored.Any(budget => budget.Id == alert.BudgetId)).ToArray(),
                DataUsageBudgetNotificationsEnabled = notificationsEnabled
            };
        });
        return result is ContentDialogResult.Primary or ContentDialogResult.Secondary;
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

using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ModernTinyWall.Models;
using ModernTinyWall.Services;
using ModernTinyWall.ViewModels;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using WinRT.Interop;

namespace ModernTinyWall.Views;

public sealed partial class ConnectivityRepairPage : Page
{
    private readonly ConnectivityRepairPageViewModel _viewModel =
        new(App.Services.GetRequiredService<ConnectivityRepairService>());
    private readonly IDialogueService _dialogueService = new DialogueService();
    private IReadOnlyList<RepairApplicationOption>? _renderedApplications;
    private bool _rendering;

    public ConnectivityRepairPage()
    {
        InitializeComponent();
        BlocksTable.Configure("repairBlocks",
            TableColumn.Text<RepairBlockRow>("protocol", "Protocol", 80, row => row.Protocol),
            TableColumn.Text<RepairBlockRow>("address", "Remote address", 190, row => row.RemoteAddress),
            TableColumn.Text<RepairBlockRow>("port", "Port", 70, row => row.RemotePort),
            TableColumn.Text<RepairBlockRow>("direction", "Direction", 80, row => row.Direction),
            TableColumn.Value<RepairBlockRow, int>("records", "Records", 80, row => row.Block.SampledRecords),
            TableColumn.Value<RepairBlockRow, DateTimeOffset>("first", "First sampled", 150, row => row.FirstSampled),
            TableColumn.Value<RepairBlockRow, DateTimeOffset>("last", "Last sampled", 150, row => row.LastSampled),
            TableColumn.Text<RepairBlockRow>("rule", "Rule preview", 210, row => row.RuleStatus));
        MatchesTable.Configure("repairMatches",
            TableColumn.Value<RepairMatchRow, int>("scope", "Applies to", 230, row => (int)row.Match.Kind, display: row => row.Scope),
            TableColumn.Text<RepairMatchRow>("name", "Name", 160, row => row.Name),
            TableColumn.Text<RepairMatchRow>("policy", "Policy", 190, row => row.Policy),
            TableColumn.Text<RepairMatchRow>("duration", "Duration", 160, row => row.Duration),
            TableColumn.Text<RepairMatchRow>("note", "Note", 420, row => row.Note));
        BlocksTable.ItemsSource = _viewModel.Blocks;
        MatchesTable.ItemsSource = _viewModel.Matches;
        LimitationsList.ItemsSource = _viewModel.Limitations;
        NoticesList.ItemsSource = _viewModel.ExceptionNotices;
        ExceptionCoverage.Text = RepairExceptionReviewer.CoverageNote;
        _rendering = true;
        try
        {
            WindowPicker.ItemsSource = RepairWindow.Options;
            WindowPicker.SelectedItem = _viewModel.SelectedWindow;
            DurationPicker.ItemsSource = RepairDuration.Options;
            DurationPicker.SelectedItem = _viewModel.SelectedDuration;
        }
        finally
        {
            _rendering = false;
        }

        Loaded += Page_Loaded;
        Unloaded += Page_Unloaded;
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        _viewModel.Changed += ViewModel_Changed;
        Render();
        await RunAsync(_viewModel.LoadAsync);
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e) => _viewModel.Changed -= ViewModel_Changed;

    private void ViewModel_Changed()
    {
        if (DispatcherQueue.HasThreadAccess)
            Render();
        else
            DispatcherQueue.TryEnqueue(Render);
    }

    private void Render()
    {
        _rendering = true;
        try
        {
            if (!ReferenceEquals(_renderedApplications, _viewModel.Applications))
            {
                _renderedApplications = _viewModel.Applications;
                ApplicationPicker.ItemsSource = _renderedApplications;
            }

            if (!ReferenceEquals(ApplicationPicker.SelectedItem, _viewModel.SelectedApplication))
                ApplicationPicker.SelectedItem = _viewModel.SelectedApplication;
            ApplicationsStatus.Text = _viewModel.ApplicationsStatus;
            ApplicationPath.Text = _viewModel.SelectedApplication is { } selected
                ? $"Application: {selected.Choice.Application.Identity}"
                : string.Empty;
            EvidenceSummary.Text = _viewModel.EvidenceSummary;
            CoverageText.Text = $"Tracking status: {_viewModel.CoverageText}";
            ExceptionsSummary.Text = _viewModel.ExceptionsSummary;
            PreviewBox.Text = _viewModel.PreviewText;
            ApplyButton.IsEnabled = _viewModel.CanApply;
            UndoButton.Visibility = _viewModel.HasUndo ? Visibility.Visible : Visibility.Collapsed;
            UndoButton.IsEnabled = _viewModel.CanUndo;
            BusyRing.IsActive = _viewModel.IsBusy;
            ApplicationPicker.IsEnabled = WindowPicker.IsEnabled = DurationPicker.IsEnabled = !_viewModel.IsBusy;
            StatusBar.IsOpen = !string.IsNullOrEmpty(_viewModel.StatusMessage);
            StatusBar.Message = _viewModel.StatusMessage;
            (StatusBar.Severity, StatusBar.Title) = _viewModel.StatusSeverity switch
            {
                RepairStatusSeverity.Success => (InfoBarSeverity.Success, "Done"),
                RepairStatusSeverity.Warning => (InfoBarSeverity.Warning, "Done, with a warning"),
                RepairStatusSeverity.Error => (InfoBarSeverity.Error, "Not completed"),
                _ => (InfoBarSeverity.Informational, "Note")
            };
        }
        finally
        {
            _rendering = false;
        }
    }

    private async void ApplicationPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_rendering)
            return;
        var option = ApplicationPicker.SelectedItem as RepairApplicationOption;
        await RunAsync(() => _viewModel.SelectApplicationAsync(option));
    }

    private async void WindowPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_rendering || WindowPicker.SelectedItem is not RepairWindow window)
            return;
        await RunAsync(() => _viewModel.SetWindowAsync(window));
    }

    private void DurationPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_rendering || DurationPicker.SelectedItem is not RepairDuration duration)
            return;
        _viewModel.SelectDuration(duration);
    }

    private void BlocksTable_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        _viewModel.SelectBlock(BlocksTable.SelectedItem as RepairBlockRow);

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RunAsync(_viewModel.LoadAsync);

    private async void ChooseExecutable_Click(object sender, RoutedEventArgs e)
    {
        if (App.MainWindow is not { } window)
            return;
        var picked = FilePickerService.PickExecutable(WindowNative.GetWindowHandle(window), "Choose an application to review");
        if (picked is not null)
            await RunAsync(() => _viewModel.SelectExecutableAsync(picked));
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Proposal is not { } proposal || !_viewModel.CanApply)
            return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Save this rule?",
            Content = new ScrollViewer
            {
                MaxHeight = 480,
                Content = new TextBlock { Text = _viewModel.ConfirmationText, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }
            },
            PrimaryButtonText = "Save rule",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary)
        {
            _viewModel.NoteCancelled();
            return;
        }

        await RunAsync(() => _viewModel.ApplyAsync(proposal));
    }

    private async void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.CanUndo)
            return;
        if (!await _dialogueService.ConfirmAsync(XamlRoot, "Undo rule change",
            "Restore the settings from before this change? Undo is refused if the service settings have changed since then.", "Undo"))
            return;
        await RunAsync(_viewModel.UndoAsync);
    }

    private async Task RunAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Connectivity repair failed: {ex}");
            StatusBar.Severity = InfoBarSeverity.Error;
            StatusBar.Title = "Not completed";
            StatusBar.Message = $"Something went wrong ({ex.Message}). Nothing was saved unless a message above says so; check Rule change history in Exceptions.";
            StatusBar.IsOpen = true;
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

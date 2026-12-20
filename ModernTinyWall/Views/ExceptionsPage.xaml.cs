using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ModernTinyWall.Exceptions;
using ModernTinyWall.Models;
using ModernTinyWall.Services;
using ModernTinyWall.ViewModels;
using System;
using System.Linq;
using System.Threading.Tasks;
using WinRT.Interop;

namespace ModernTinyWall.Views;

public sealed partial class ExceptionsPage : Page
{
    private readonly IDialogueService _dialogueService = new DialogueService();
    private readonly ITinyWallExceptionStore _exceptionStore = App.Services.GetRequiredService<ITinyWallExceptionStore>();
    internal ExceptionsPageViewModel ViewModel { get; } = new();

    internal IAsyncRelayCommand AddCommand { get; }

    internal IAsyncRelayCommand ModifyCommand { get; }

    internal IAsyncRelayCommand RemoveCommand { get; }

    internal IAsyncRelayCommand RemoveAllCommand { get; }

    public ExceptionsPage()
    {
        AddCommand = new AsyncRelayCommand(AddAsync);
        ModifyCommand = new AsyncRelayCommand(ModifyAsync);
        RemoveCommand = new AsyncRelayCommand(RemoveAsync);
        RemoveAllCommand = new AsyncRelayCommand(RemoveAllAsync);
        InitializeComponent();
        ExceptionsList.Configure("exceptions",
            TableColumn.Text<ExceptionRowViewModel>("name", "Application", 240, row => row.Name),
            TableColumn.Text<ExceptionRowViewModel>("type", "Type", 110, row => row.SubjectType),
            TableColumn.Text<ExceptionRowViewModel>("details", "Details", 280, row => row.Details),
            TableColumn.Text<ExceptionRowViewModel>("policy", "Policy", 180, row => row.Policy),
            TableColumn.Value<ExceptionRowViewModel, DateTime?>("created", "Created / expiry", 170, row => TableSortValues.Created(row.Created)),
            TableColumn.Text<ExceptionRowViewModel>("review", "Review guidance", 280, row => row.ReviewFinding),
            TableColumn.Text<ExceptionRowViewModel>("tags", "Tags", 180, row => row.Tags));
        ExceptionsList.EnableGrouping(item => (item as ExceptionRowViewModel)?.IconPath);
        ExceptionsList.EnableFileInformation(item =>
        {
            var row = (ExceptionRowViewModel)item;
            return new ApplicationFileTarget(row.Name, row.IconPath, $"Rule type: {row.SubjectType}\n{row.Details}");
        });
        Loaded += ExceptionsPage_Loaded;
    }

    private async void ExceptionsPage_Loaded(object sender, RoutedEventArgs e)
    {
        ApplyFilters();
        await ViewModel.RefreshCommand.ExecuteAsync(null);
    }

    private void Filters_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
            ApplyFilters();
    }

    private void ApplyFilters()
    {
        var type = (TypeFilter.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "All types";
        var policy = (PolicyFilter.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "All policies";
        var ageDays = AgeFilter.SelectedIndex switch
        {
            1 => 1,
            2 => 7,
            3 => 30,
            _ => 0
        };
        ViewModel.SetFilters(type, policy, ageDays);
        ViewModel.SetTargetFilter(TargetFilter.SelectedIndex switch
        {
            1 => RuleTargetStatus.NotFound,
            2 => RuleTargetStatus.CannotVerify,
            3 => RuleTargetStatus.Present,
            _ => null
        });
    }

    private async void ReviewTargets_Click(object sender, RoutedEventArgs e)
    {
        var review = ViewModel.GetTargetReview();
        if (review.Count == 0)
        {
            await _dialogueService.ShowMessageAsync(XamlRoot, "Review missing targets",
                "Every checked executable and service rule's target file was found. Package and global rules are not checked.");
            return;
        }

        var notFound = review.Count(row => row.TargetStatus == RuleTargetStatus.NotFound);
        var list = new ListView
        {
            ItemsSource = review.Select(row => $"{(row.TargetStatus == RuleTargetStatus.NotFound ? "Not found" : "Cannot verify")}: {row.Name} ({row.Policy})\n{row.IconPath}\n{row.TargetReason}").ToArray(),
            SelectionMode = ListViewSelectionMode.None,
            MaxHeight = 320
        };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock
        {
            Text = "Not found means the file is missing from a ready local fixed drive whose folder could be listed; the application may have been uninstalled or moved. " +
                "Cannot verify covers network, removable or disconnected drives, inaccessible folders and paths the service resolves itself, so those rules may still be in use. " +
                "Nothing is removed automatically. Recommended action: confirm the application is no longer installed, then show these rules, select the ones to remove and use Remove selected.",
            TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(list);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"Review missing targets ({notFound} not found, {review.Count - notFound} cannot verify)",
            Content = panel,
            PrimaryButtonText = "Show not found",
            IsPrimaryButtonEnabled = notFound > 0,
            SecondaryButtonText = "Show cannot verify",
            IsSecondaryButtonEnabled = review.Count > notFound,
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close
        };
        var result = await ShowDialogAsync(dialog);
        if (result == ContentDialogResult.Primary)
            TargetFilter.SelectedIndex = 1;
        else if (result == ContentDialogResult.Secondary)
            TargetFilter.SelectedIndex = 2;
    }

    private void ExceptionsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ViewModel.SelectedException = ExceptionsList.SelectedItems.Count == 1
            ? ExceptionsList.SelectedItems[0] as ExceptionRowViewModel : null;
    }

    private void TagFilter_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox textBox)
            ViewModel.SetTagFilter(textBox.Text);
    }

    private async void EditTags_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedException is not { } selected)
        {
            await _dialogueService.ShowMessageAsync(XamlRoot, "Edit rule tags", "Select exactly one exception.");
            return;
        }

        var tags = new TextBox
        {
            Header = "Tags, separated by commas",
            Text = selected.Tags,
            MaxLength = 200
        };
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(tags);
        content.Children.Add(new TextBlock
        {
            Text = "Tags are stored only on this PC and do not affect firewall rules. Recreating a rule can remove its tags.",
            TextWrapping = TextWrapping.Wrap
        });
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Edit rule tags",
            Content = content,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel"
        };
        if (await ShowDialogAsync(dialog) == ContentDialogResult.Primary)
            await ViewModel.SetTagsAsync(selected.Id, tags.Text);
    }

    private async Task AddAsync()
    {
        var sourceType = await ShowAddSourceDialogAsync();
        if (sourceType == "Executable")
        {
            var executablePath = FilePickerService.PickOpenFile(WindowNative.GetWindowHandle(App.MainWindow), "Choose executable");
            if (executablePath is not null)
            {
                await ViewModel.AddExecutableExceptionsAsync(executablePath);
                return;
            }
        }
        else if (sourceType == "Service")
        {
            var serviceRequest = await ShowServiceExceptionDialogAsync();
            if (serviceRequest is not null)
            {
                await ViewModel.AddServiceExceptionAsync(serviceRequest.Value.ExecutablePath, serviceRequest.Value.ServiceName);
                return;
            }
        }
        else if (sourceType == "Package")
        {
            var packageRequest = await ShowPackageExceptionDialogAsync();
            if (packageRequest is not null)
            {
                await ViewModel.AddPackageExceptionAsync(packageRequest.Value.PackageSid, packageRequest.Value.DisplayName, packageRequest.Value.PublisherId, packageRequest.Value.Publisher);
                return;
            }
        }

        var request = await ShowExceptionEditorAsync("Add exception");
        if (request is not null)
            await ViewModel.AddExceptionAsync(request.Value.SubjectType, request.Value.Name, request.Value.Details, request.Value.Policy, request.Value.RemoteTcpPorts, request.Value.LocalTcpPorts, request.Value.RemoteUdpPorts, request.Value.LocalUdpPorts);
    }

    private async Task ModifyAsync()
    {
        if (ViewModel.SelectedException is null)
        {
            await _dialogueService.ShowMessageAsync(XamlRoot, "Modify exception", "Select exactly one exception to modify.");
            return;
        }

        var request = await ShowExceptionEditorAsync("Modify exception", ViewModel.SelectedException);
        if (request is not null)
            await ViewModel.ModifySelectedAsync(request.Value.SubjectType, request.Value.Name, request.Value.Details, request.Value.Policy, request.Value.RemoteTcpPorts, request.Value.LocalTcpPorts, request.Value.RemoteUdpPorts, request.Value.LocalUdpPorts);
    }

    private async Task RemoveAsync()
    {
        var selected = ExceptionsList.SelectedItems.OfType<ExceptionRowViewModel>().ToArray();
        if (selected.Length == 0)
        {
            await _dialogueService.ShowMessageAsync(XamlRoot, "Remove exception", "Select an exception to remove.");
            return;
        }

        if (await _dialogueService.ConfirmAsync(XamlRoot, "Remove selected exceptions",
            $"Remove {selected.Length} selected exception{(selected.Length == 1 ? string.Empty : "s")}? This may change firewall protection.", "Remove"))
            await ViewModel.RemoveSelectedAsync(selected.Select(row => row.Id).ToArray());
    }

    private async Task RemoveAllAsync()
    {
        if (await _dialogueService.ConfirmAsync(XamlRoot, "Remove all exceptions", "Remove all application exceptions?", "Remove all"))
            await ViewModel.RemoveAllAsync();
    }

    private const string RuleBackupPortability =
        "Each rule's subject, policy (ports, rule lists and local-network scope), child-process setting and local tags are kept. " +
        "Temporary allowances are not included. Rules are imported into the active profile, rule history is not transferred, " +
        "and executable or service paths must exist at the same location on the PC that imports the backup.";

    private async void BackUpRules_Click(object sender, RoutedEventArgs e)
    {
        var selected = ExceptionsList.SelectedItems.OfType<ExceptionRowViewModel>().ToArray();
        if (selected.Length == 0)
        {
            await _dialogueService.ShowMessageAsync(XamlRoot, "Back up rules",
                "Select the rules to include in the backup. Use filters and multiple selection to choose a subset.");
            return;
        }

        if (!await _dialogueService.ConfirmAsync(XamlRoot, "Back up rules",
                $"Back up {selected.Length} selected rule{(selected.Length == 1 ? string.Empty : "s")}?\n\n{RuleBackupPortability}", "Choose file"))
            return;
        var path = FilePickerService.PickSaveRuleBackupFile(WindowNative.GetWindowHandle(App.MainWindow), "Back up selected rules",
            $"ModernTinyWall-rules-{DateTime.Now:yyyyMMdd}.twrules");
        if (path is null)
            return;
        var message = await ViewModel.ExportRuleBackupAsync(selected.Select(row => row.Id).ToArray(), path);
        await _dialogueService.ShowMessageAsync(XamlRoot, "Back up rules", message);
    }

    private async void ImportRules_Click(object sender, RoutedEventArgs e)
    {
        var path = FilePickerService.PickOpenRuleBackupFile(WindowNative.GetWindowHandle(App.MainWindow), "Import rule backup");
        if (path is null)
            return;

        RuleImportPreview preview;
        try
        {
            preview = await _exceptionStore.PreviewRuleImportAsync(path);
        }
        catch (Exception ex)
        {
            await _dialogueService.ShowMessageAsync(XamlRoot, "Import rule backup", $"Could not preview the backup; nothing was changed: {ex.Message}");
            return;
        }

        var replace = new CheckBox
        {
            Content = $"Replace existing rules for {preview.ConflictCount} conflicting subject{(preview.ConflictCount == 1 ? string.Empty : "s")}",
            IsEnabled = preview.ConflictCount > 0
        };
        var details = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = RuleBackupPortability, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(replace);
        panel.Children.Add(new ScrollViewer { Content = details, MaxHeight = 320 });
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Preview rule import",
            Content = panel,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        void Update()
        {
            var replaceConflicts = replace.IsChecked == true;
            var count = preview.AddCount + (replaceConflicts ? preview.ConflictCount : 0);
            details.Text = preview.Describe(replaceConflicts);
            dialog.PrimaryButtonText = $"Import {count} rule{(count == 1 ? string.Empty : "s")}";
            dialog.IsPrimaryButtonEnabled = count > 0;
        }
        replace.Checked += (_, _) => Update();
        replace.Unchecked += (_, _) => Update();
        Update();

        if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary)
            return;
        var message = await ViewModel.ApplyRuleImportAsync(preview, replace.IsChecked == true);
        await _dialogueService.ShowMessageAsync(XamlRoot, "Import rule backup", message);
    }

    private async void RuleHistory_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var history = await _exceptionStore.GetRuleChangeHistoryAsync();
            var list = new ListView { ItemsSource = history, DisplayMemberPath = nameof(RuleChangeRecord.Label), MaxHeight = 220 };
            var details = new TextBlock { Text = "Select a change to see its recorded preview.", TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            var panel = new StackPanel { Spacing = 8 };
            panel.Children.Add(new TextBlock
            {
                Text = "Undo is offered only after verifying the service revision and settings; they are checked again before saving. Expired temporary exceptions cannot be restored. Pending connection decisions cannot be undone. Up to 100 records are stored on this PC.",
                TextWrapping = TextWrapping.Wrap
            });
            panel.Children.Add(list);
            panel.Children.Add(new ScrollViewer { Content = details, MaxHeight = 220 });
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Rule change history",
                Content = panel,
                PrimaryButtonText = "Undo selected",
                IsPrimaryButtonEnabled = false,
                CloseButtonText = "Close",
                DefaultButton = ContentDialogButton.Close
            };
            list.SelectionChanged += (_, _) =>
            {
                var selected = list.SelectedItem as RuleChangeRecord;
                details.Text = selected is null ? "Select a change to see its recorded preview."
                    : $"{selected.Summary}\n\n{selected.UndoAvailability}";
                dialog.IsPrimaryButtonEnabled = selected?.CanUndo == true;
            };
            if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary || list.SelectedItem is not RuleChangeRecord selected)
                return;
            if (!await _dialogueService.ConfirmAsync(XamlRoot, "Undo rule change",
                "Restore the settings from before this change? Undo will be refused if the service settings have changed since then. Pending connection decisions cannot be reversed.", "Undo"))
                return;
            var result = await _exceptionStore.UndoRuleChangeAsync(selected.Id);
            await _dialogueService.ShowMessageAsync(XamlRoot, "Undo rule change", result.Message);
            await ViewModel.RefreshCommand.ExecuteAsync(null);
        }
        catch (Exception ex)
        {
            await _dialogueService.ShowMessageAsync(XamlRoot, "Rule change history", $"Could not read rule history: {ex.Message}");
        }
    }

    private async Task<ExceptionEditorRequest?> ShowExceptionEditorAsync(string title, ExceptionRowViewModel? existing = null)
    {
        var subjectType = new ComboBox
        {
            Header = "Type",
            ItemsSource = new[] { "Executable", "Service", "Global", "UWP app" },
            SelectedItem = existing?.SubjectType ?? "Executable"
        };
        var nameBox = new TextBox { Header = "Name", Text = existing?.Name ?? string.Empty };
        var detailsBox = new TextBox { Header = "Details", Text = existing?.Details ?? string.Empty };
        var policyBox = new ComboBox
        {
            Header = "Policy",
            ItemsSource = new[] { "Unrestricted", "Hard block", "TCP/UDP" },
            SelectedItem = existing?.Policy.Contains("Hard block") == true ? "Hard block" : existing?.Policy.Contains("TCP") == true ? "TCP/UDP" : "Unrestricted"
        };
        var remoteTcpBox = new TextBox { Header = "Remote TCP ports", PlaceholderText = "Example: 80,443" };
        var localTcpBox = new TextBox { Header = "Local TCP listener ports", PlaceholderText = "Example: 8080" };
        var remoteUdpBox = new TextBox { Header = "Remote UDP ports", PlaceholderText = "Example: 53" };
        var localUdpBox = new TextBox { Header = "Local UDP listener ports", PlaceholderText = "Example: 5353" };

        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(subjectType);
        panel.Children.Add(nameBox);
        panel.Children.Add(detailsBox);
        panel.Children.Add(policyBox);
        panel.Children.Add(remoteTcpBox);
        panel.Children.Add(localTcpBox);
        panel.Children.Add(remoteUdpBox);
        panel.Children.Add(localUdpBox);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = panel,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel"
        };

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

        if (await completion.Task != ContentDialogResult.Primary)
            return null;

        return new ExceptionEditorRequest(
            subjectType.SelectedItem as string ?? "Executable",
            nameBox.Text,
            detailsBox.Text,
            policyBox.SelectedItem as string ?? "Unrestricted",
            remoteTcpBox.Text,
            localTcpBox.Text,
            remoteUdpBox.Text,
            localUdpBox.Text);
    }

    private async Task<string> ShowAddSourceDialogAsync()
    {
        var sourceType = new ComboBox
        {
            Header = "Source",
            ItemsSource = new[] { "Executable", "Service", "Package", "Manual" },
            SelectedItem = "Executable"
        };

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Add exception",
            Content = sourceType,
            PrimaryButtonText = "Continue",
            CloseButtonText = "Cancel"
        };

        return await ShowDialogAsync(dialog) == ContentDialogResult.Primary
            ? sourceType.SelectedItem as string ?? "Manual"
            : "Manual";
    }

    private async Task<ServiceExceptionRequest?> ShowServiceExceptionDialogAsync()
    {
        var serviceNameBox = new TextBox { Header = "Service name" };
        var executablePathBox = new TextBox { Header = "Executable path" };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(serviceNameBox);
        panel.Children.Add(executablePathBox);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Add service exception",
            Content = panel,
            PrimaryButtonText = "Add",
            CloseButtonText = "Cancel"
        };

        if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary)
            return null;

        return new ServiceExceptionRequest(executablePathBox.Text, serviceNameBox.Text);
    }

    private async Task<PackageExceptionRequest?> ShowPackageExceptionDialogAsync()
    {
        var packageSidBox = new TextBox { Header = "Package SID" };
        var displayNameBox = new TextBox { Header = "Display name" };
        var publisherIdBox = new TextBox { Header = "Publisher ID" };
        var publisherBox = new TextBox { Header = "Publisher" };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(packageSidBox);
        panel.Children.Add(displayNameBox);
        panel.Children.Add(publisherIdBox);
        panel.Children.Add(publisherBox);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Add package exception",
            Content = panel,
            PrimaryButtonText = "Add",
            CloseButtonText = "Cancel"
        };

        if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary)
            return null;

        return new PackageExceptionRequest(packageSidBox.Text, displayNameBox.Text, publisherIdBox.Text, publisherBox.Text);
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

    private readonly record struct ExceptionEditorRequest(string SubjectType, string Name, string Details, string Policy, string RemoteTcpPorts, string LocalTcpPorts, string RemoteUdpPorts, string LocalUdpPorts);
    private readonly record struct ServiceExceptionRequest(string ExecutablePath, string ServiceName);
    private readonly record struct PackageExceptionRequest(string PackageSid, string DisplayName, string PublisherId, string Publisher);
}

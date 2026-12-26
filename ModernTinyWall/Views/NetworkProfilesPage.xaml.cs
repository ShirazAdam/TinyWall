using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ModernTinyWall.Models;
using ModernTinyWall.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace ModernTinyWall.Views;

public sealed partial class NetworkProfilesPage : Page
{
    private const string DoNotSwitch = "Don't switch";
    private readonly NetworkProfilesService _service = App.Services.GetRequiredService<NetworkProfilesService>();
    private readonly NetworkProfileMonitor _monitor = App.Services.GetRequiredService<NetworkProfileMonitor>();
    private readonly IOptionsService _options = new OptionsService();
    private ProfileSwitchPreview? _preview;
    private TinyWallPolicySummary? _policy;
    private bool _busy;

    public NetworkProfilesPage()
    {
        InitializeComponent();
        Loaded += Page_Loaded;
        Unloaded += (_, _) => _monitor.ProfileChanged -= Monitor_ProfileChanged;
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        _monitor.ProfileChanged += Monitor_ProfileChanged;
        await RunAsync(LoadAsync);
    }

    private void Monitor_ProfileChanged() => DispatcherQueue.TryEnqueue(async () => await RunAsync(LoadAsync));

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RunAsync(LoadAsync);

    private async Task LoadAsync()
    {
        var overview = await _service.GetOverviewAsync();
        Render(overview);
        await LoadAutoSwitchAsync();
        await LoadHistoryAsync();
    }

    private void Render(NetworkProfilesOverview overview)
    {
        ContextBar.Message = overview.Context.Summary;
        ContextBar.Severity = overview.Context.Kind switch
        {
            NetworkContextKind.Single => InfoBarSeverity.Informational,
            NetworkContextKind.Unavailable => InfoBarSeverity.Error,
            _ => InfoBarSeverity.Warning
        };
        NetworksList.ItemsSource = NetworkRow.Build(overview.Windows);
        _policy = overview.Policy;
        PolicyBar.IsOpen = overview.Policy is null;
        PolicyBar.Message = overview.PolicyUnavailable ?? string.Empty;
        CoverageList.ItemsSource = overview.Policy?.CoverageNotes() ?? [];
        ProfilesList.ItemsSource = overview.Policy?.Profiles ?? [];
        var stored = overview.Policy?.Profiles.Where(profile => !profile.IsActive).Select(profile => profile.Name).ToArray() ?? [];
        SwitchPicker.ItemsSource = stored;
        DeletePicker.ItemsSource = stored;
        ClearPreview();
        UpdatedText.Text = $"Updated {DateTime.Now:T}";
    }

    private async Task LoadAutoSwitchAsync()
    {
        var options = await _options.LoadAsync();
        AutoSwitchToggle.IsOn = options.NetworkProfileAutoSwitch;
        var mappings = options.NetworkProfileMappings ?? new Dictionary<string, string>();
        var names = _policy?.Profiles.Select(profile => profile.Name).ToList() ?? [];
        foreach (var (picker, category) in MapPickers())
        {
            mappings.TryGetValue(category.ToString(), out var mapped);
            var items = new List<string> { DoNotSwitch };
            items.AddRange(names);
            if (!string.IsNullOrWhiteSpace(mapped) && !names.Any(name => TinyWallPolicySummary.IsActiveName(name, mapped)))
                items.Add(mapped);
            picker.ItemsSource = items;
            picker.SelectedItem = string.IsNullOrWhiteSpace(mapped)
                ? DoNotSwitch
                : items.FirstOrDefault(item => TinyWallPolicySummary.IsActiveName(item, mapped)) ?? DoNotSwitch;
        }
        var schedule = options.ProfileSchedule ?? new ProfileSchedule();
        ScheduleToggle.IsOn = schedule.Enabled;
        if (!string.IsNullOrWhiteSpace(schedule.Target) && !names.Any(name => TinyWallPolicySummary.IsActiveName(name, schedule.Target)))
            names.Add(schedule.Target);
        ScheduleProfilePicker.ItemsSource = names;
        ScheduleProfilePicker.SelectedItem = names.FirstOrDefault(name => TinyWallPolicySummary.IsActiveName(name, schedule.Target));
        ScheduleStartPicker.Time = TimeSpan.FromMinutes(schedule.StartMinute is >= 0 and < 1440 ? schedule.StartMinute : 9 * 60);
        ScheduleEndPicker.Time = TimeSpan.FromMinutes(schedule.EndMinute is >= 0 and < 1440 ? schedule.EndMinute : 17 * 60);
    }

    private async Task LoadHistoryAsync()
    {
        try
        {
            HistoryList.ItemsSource = await _service.GetHistoryAsync();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            HistoryList.ItemsSource = Array.Empty<ProfileChangeRecord>();
            ShowStatus(InfoBarSeverity.Warning, "History unavailable", $"Profile change history could not be read: {ex.Message}");
        }

        UndoButton.IsEnabled = false;
    }

    private (ComboBox Picker, WindowsNetworkCategory Category)[] MapPickers() =>
    [
        (PublicMapPicker, WindowsNetworkCategory.Public),
        (PrivateMapPicker, WindowsNetworkCategory.Private),
        (DomainMapPicker, WindowsNetworkCategory.DomainAuthenticated)
    ];

    private void ClearPreview()
    {
        _preview = null;
        PreviewBox.Text = string.Empty;
        SwitchButton.IsEnabled = false;
        PreviewButton.IsEnabled = SwitchPicker.SelectedItem is string;
    }

    private void SwitchPicker_SelectionChanged(object sender, SelectionChangedEventArgs e) => ClearPreview();

    private async void PreviewSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (SwitchPicker.SelectedItem is not string target)
            return;
        await RunAsync(async () =>
        {
            ClearPreview();
            var result = await _service.PreviewSwitchAsync(target);
            if (result.Preview is not { } preview)
            {
                PreviewBox.Text = result.Failure ?? "The switch could not be previewed.";
                return;
            }

            _preview = preview;
            PreviewBox.Text = preview.Plan.Describe();
            SwitchButton.IsEnabled = true;
        });
    }

    private async void Switch_Click(object sender, RoutedEventArgs e)
    {
        if (_preview is not { } preview)
            return;
        if (!await ConfirmAsync($"Switch to \"{preview.Plan.ToProfile}\"?", preview.Plan.Describe(), "Switch profile", preview.Plan.Widens))
        {
            ShowStatus(InfoBarSeverity.Informational, "Cancelled", "Nothing was switched.");
            return;
        }

        await RunAsync(async () =>
        {
            var result = await _service.ApplySwitchAsync(preview, wideningConfirmed: preview.Plan.Widens);
            await ReportAsync(result);
        });
    }

    private async void Create_Click(object sender, RoutedEventArgs e)
    {
        var name = NewNameBox.Text.Trim();
        var copy = StartFromPicker.SelectedIndex == 1;
        if (name.Length == 0)
        {
            ShowStatus(InfoBarSeverity.Warning, "Not completed", "Enter a profile name.");
            return;
        }

        var text = copy
            ? $"Create the stored profile \"{name}\" as a copy of the active profile's permanent rules, special profiles, local subnet and display-off settings? Temporary rules are not copied. The new profile is not applied, so traffic is unchanged."
            : $"Create the empty stored profile \"{name}\"? It has no rules, no special profiles and blocks the local subnet. It is not applied, so traffic is unchanged.";
        if (!await ConfirmAsync("Create profile?", text, "Create profile", false))
            return;
        await RunAsync(async () =>
        {
            var result = await _service.CreateProfileAsync(name, copy);
            if (result.Success)
                NewNameBox.Text = string.Empty;
            await ReportAsync(result);
        });
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (DeletePicker.SelectedItem is not string name)
        {
            ShowStatus(InfoBarSeverity.Warning, "Not completed", "Choose a stored profile to delete.");
            return;
        }

        var summary = _policy?.Profiles.FirstOrDefault(profile => profile.Name == name);
        if (!await ConfirmAsync($"Delete \"{name}\"?",
            $"Delete the stored profile \"{name}\"{(summary is null ? string.Empty : $" ({summary.Details})")}? It is not active, so traffic is unchanged. Automatic switching set to use it will keep the current profile instead. You can undo this from Profile change history while the settings are unchanged.",
            "Delete profile", false))
            return;
        await RunAsync(async () => await ReportAsync(await _service.DeleteProfileAsync(name)));
    }

    private async void SaveAutoSwitch_Click(object sender, RoutedEventArgs e)
    {
        var mappings = new Dictionary<string, string>();
        foreach (var (picker, category) in MapPickers())
        {
            if (picker.SelectedItem is string name && name != DoNotSwitch)
                mappings[category.ToString()] = name;
        }

        var enable = AutoSwitchToggle.IsOn;
        var text = enable
            ? "Turn on automatic switching with these settings?\n\n"
                + string.Join("\n", MapPickers().Select(item => $"{NetworkContextAnalyser.Describe(item.Category)} networks: {(mappings.TryGetValue(item.Category.ToString(), out var value) ? value : DoNotSwitch)}"))
                + "\n\nModern TinyWall will switch by itself only when one non-VPN network with a known category is connected and the preview identifies no widening or uncertainty. The preview cannot guarantee the effective firewall outcome. Other switches are suggested in a notification for you to review here. Ambiguous, unknown and VPN networks keep the current profile. If scheduled switching is also enabled, both are paused. Automatic switches are recorded in Profile change history."
            : "Turn off automatic switching? The current profile stays active.";
        if (!await ConfirmAsync("Save automatic switching?", text, "Save", false))
            return;
        await RunAsync(async () =>
        {
            await _options.UpdateAsync(options => options with { NetworkProfileAutoSwitch = enable, NetworkProfileMappings = mappings });
            _monitor.RequestCheck();
            ShowStatus(InfoBarSeverity.Success, "Saved", enable ? "Automatic switching is on." : "Automatic switching is off.");
        });
    }

    private async void SaveSchedule_Click(object sender, RoutedEventArgs e)
    {
        var schedule = new ProfileSchedule
        {
            Enabled = ScheduleToggle.IsOn,
            Target = ScheduleProfilePicker.SelectedItem as string ?? string.Empty,
            StartMinute = (int)ScheduleStartPicker.Time.TotalMinutes,
            EndMinute = (int)ScheduleEndPicker.Time.TotalMinutes
        };
        if (schedule.Enabled && schedule.Validate() is { } error)
        {
            ShowStatus(InfoBarSeverity.Warning, "Schedule not saved", error);
            return;
        }
        var text = schedule.Enabled
            ? $"Use \"{schedule.Target}\" daily from {ScheduleStartPicker.Time:hh\\:mm} until {ScheduleEndPicker.Time:hh\\:mm} local time? The end is exclusive and no previous profile is restored. Only switches without identified widening or uncertainty can run automatically. The preview cannot guarantee the effective firewall outcome. If network-based switching is also enabled, both are paused."
            : "Turn off scheduled switching? The current profile stays active.";
        if (!await ConfirmAsync("Save schedule?", text, "Save", false))
            return;
        await RunAsync(async () =>
        {
            await _options.UpdateAsync(options => options with { ProfileSchedule = schedule });
            _monitor.RequestCheck();
            ShowStatus(InfoBarSeverity.Success, "Saved", schedule.Enabled ? "Scheduled switching is on." : "Scheduled switching is off.");
        });
    }

    private void HistoryList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        UndoButton.IsEnabled = HistoryList.SelectedItem is ProfileChangeRecord { IsApplied: true };

    private async void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (HistoryList.SelectedItem is not ProfileChangeRecord { IsApplied: true } record)
            return;
        await RunAsync(async () =>
        {
            var preview = await _service.PreviewUndoAsync(record.Id);
            if (!preview.IsAllowed)
            {
                ShowStatus(InfoBarSeverity.Warning, "Undo unavailable", preview.Refusal!);
                return;
            }

            if (!await ConfirmAsync("Undo this profile change?", preview.Text, "Undo", preview.Widens))
                return;
            await ReportAsync(await _service.UndoAsync(record.Id, preview.Text, preview.Widens));
        });
    }

    private async Task ReportAsync(ProfileOperationResult result)
    {
        ShowStatus(result.Success ? result.HasWarning ? InfoBarSeverity.Warning : InfoBarSeverity.Success : InfoBarSeverity.Error,
            result.Success ? "Done" : "Not completed", result.Message);
        var status = (StatusBar.Severity, StatusBar.Title, StatusBar.Message);
        await LoadAsync();
        ShowStatus(status.Severity, status.Title, status.Message);
    }

    private void ShowStatus(InfoBarSeverity severity, string title, string message)
    {
        StatusBar.Severity = severity;
        StatusBar.Title = title;
        StatusBar.Message = message;
        StatusBar.IsOpen = true;
    }

    private async Task<bool> ConfirmAsync(string title, string text, string primary, bool requireWideningAcknowledgement)
    {
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = new ScrollViewer { MaxHeight = 480, Content = body },
            PrimaryButtonText = primary,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        if (requireWideningAcknowledgement)
        {
            var acknowledgement = new CheckBox { Content = "I understand this may allow traffic that is blocked now." };
            acknowledgement.Checked += (_, _) => dialog.IsPrimaryButtonEnabled = true;
            acknowledgement.Unchecked += (_, _) => dialog.IsPrimaryButtonEnabled = false;
            body.Children.Add(acknowledgement);
            dialog.IsPrimaryButtonEnabled = false;
        }

        var completion = new TaskCompletionSource<ContentDialogResult>();
        var operation = dialog.ShowAsync();
        operation.Completed = (info, _) =>
        {
            try
            {
                completion.TrySetResult(info.GetResults());
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        };
        return await completion.Task == ContentDialogResult.Primary;
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy)
            return;
        _busy = true;
        BusyRing.IsActive = true;
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Network profiles failed: {ex}");
            ShowStatus(InfoBarSeverity.Error, "Not completed",
                $"Something went wrong ({ex.Message}). Nothing was changed unless a message says so; check Profile change history.");
        }
        finally
        {
            BusyRing.IsActive = false;
            _busy = false;
        }
    }
}

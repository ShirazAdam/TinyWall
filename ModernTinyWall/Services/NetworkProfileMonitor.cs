using ModernTinyWall.Models;
using System;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ModernTinyWall.Services;

internal sealed record NetworkProfileNotification(string Title, string Message);

/// <summary>
/// Opt-in network-based or scheduled profile switching. Switches identified as widening or uncertain are only suggested, and ambiguous,
/// unknown or VPN networks keep the current profile. The preview does not establish effective firewall behaviour.
/// </summary>
internal sealed class NetworkProfileMonitor : IDisposable
{
    private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private readonly NetworkProfilesService _service;
    private readonly IOptionsService _options;
    private readonly Timer _timer;
    private readonly Func<DateTime> _now;
    private int _running;
    private string? _lastNotified;
    private bool _started;

    public NetworkProfileMonitor(NetworkProfilesService service, IOptionsService options, Func<DateTime>? now = null)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(options);
        _service = service;
        _options = options;
        _now = now ?? (() => DateTime.Now);
        _timer = new Timer(_ => _ = CheckAsync(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public event Action<NetworkProfileNotification>? Notified;

    /// <summary>Raised after an automatic switch so open views can refresh.</summary>
    public event Action? ProfileChanged;

    public void Start()
    {
        if (_started)
            return;
        _started = true;
        NetworkChange.NetworkAddressChanged += Network_Changed;
        NetworkChange.NetworkAvailabilityChanged += Network_Changed;
        _timer.Change(Debounce, Interval);
    }

    public void Stop()
    {
        if (!_started)
            return;
        _started = false;
        NetworkChange.NetworkAddressChanged -= Network_Changed;
        NetworkChange.NetworkAvailabilityChanged -= Network_Changed;
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>Checks again soon, for example after the user changes the mappings.</summary>
    public void RequestCheck()
    {
        _lastNotified = null;
        if (_started)
            _timer.Change(TimeSpan.FromSeconds(1), Interval);
    }

    private void Network_Changed(object? sender, EventArgs e)
    {
        if (_started)
            _timer.Change(Debounce, Interval);
    }

    private async Task CheckAsync()
    {
        if (Interlocked.Exchange(ref _running, 1) == 1)
            return;
        try
        {
            if (await EvaluateAsync().ConfigureAwait(false) is { } notification)
                Notified?.Invoke(notification);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Automatic network profile check failed: {ex}");
            Notified?.Invoke(new("Automatic profile switching failed", "The check could not be completed. Refresh Network profiles to see the current profile."));
        }
        finally
        {
            Interlocked.Exchange(ref _running, 0);
        }
    }

    /// <summary>Runs one check and returns a notification when something new should be reported.</summary>
    internal async Task<NetworkProfileNotification?> EvaluateAsync(CancellationToken cancellationToken = default)
    {
        var options = await _options.LoadAsync().ConfigureAwait(false);
        var schedule = options.ProfileSchedule;
        if (options.NetworkProfileAutoSwitch && schedule?.Enabled == true)
            return Once("conflicting-automatic-settings", new("Automatic profile switching paused",
                "Network-based and scheduled switching are both enabled. Turn one off before automatic switching can resume."));
        if (!options.NetworkProfileAutoSwitch && schedule?.Enabled != true)
        {
            _lastNotified = null;
            return null;
        }

        var started = Stopwatch.GetTimestamp();
        var initialTime = schedule?.Enabled == true ? _now() : default;
        var initialZone = TimeZoneInfo.Local;
        var overview = await _service.GetOverviewAsync(cancellationToken).ConfigureAwait(false);
        // Without the service settings nothing can be switched or compared, and the network view says why.
        if (overview.Policy is null)
            return Once("service-unavailable", new("Network profile unchanged", overview.PolicyUnavailable ?? "TinyWall settings are unavailable."));
        var active = overview.Policy.ActiveProfileName;
        var decision = schedule?.Enabled == true
            ? ScheduleDecision(schedule, overview.Context, active, initialTime, initialZone)
            : AutoSwitchDecider.Decide(true, options.NetworkProfileMappings, overview.Context, active);
        var key = $"{overview.Context.Summary}|{active}|{decision.Action}|{decision.Target}";
        switch (decision.Action)
        {
            case AutoSwitchAction.None:
                _lastNotified = key;
                return null;
            case AutoSwitchAction.Stay:
                return Once(key, new("Network profile unchanged", decision.Message));
        }

        var preview = await _service.PreviewSwitchAsync(decision.Target!, cancellationToken).ConfigureAwait(false);
        if (preview.Preview is not { } ready)
            return Once(key, new("Network profile unchanged", $"{decision.Message} Staying on \"{active}\": {preview.Failure}"));
        if (!TinyWallPolicySummary.IsActiveName(active, ready.Plan.FromProfile))
            return Once(key, new("Network profile unchanged", "The active profile changed during the check. Nothing was switched."));
        if (ready.Plan.Widens)
            return Once(key, new("Review network profile",
                $"{decision.Message} Switching from \"{active}\" may allow more traffic or cannot be proven safe, so it was not done automatically. Open Network profiles to review it."));

        var latestOptions = await _options.LoadAsync().ConfigureAwait(false);
        var latestNetworks = await _service.ReadNetworksAsync(cancellationToken).ConfigureAwait(false);
        var latestTime = schedule?.Enabled == true ? _now() : default;
        var clockChanged = schedule?.Enabled == true
            && (initialZone.Id != TimeZoneInfo.Local.Id
                || Math.Abs((latestTime - initialTime - Stopwatch.GetElapsedTime(started)).TotalSeconds) > 2);
        var latestDecision = latestOptions.ProfileSchedule?.Enabled == true && !latestOptions.NetworkProfileAutoSwitch
            ? ScheduleDecision(latestOptions.ProfileSchedule, NetworkContextAnalyser.Assess(latestNetworks), active, latestTime, TimeZoneInfo.Local)
            : latestOptions.NetworkProfileAutoSwitch && latestOptions.ProfileSchedule?.Enabled != true
                ? AutoSwitchDecider.Decide(true, latestOptions.NetworkProfileMappings, NetworkContextAnalyser.Assess(latestNetworks), active)
                : new AutoSwitchDecision(AutoSwitchAction.Stay, null, string.Empty);
        if (clockChanged || JsonSerializer.Serialize(options) != JsonSerializer.Serialize(latestOptions)
            || JsonSerializer.Serialize(overview.Windows) != JsonSerializer.Serialize(latestNetworks)
            || latestDecision.Action != AutoSwitchAction.Consider
            || !TinyWallPolicySummary.IsActiveName(latestDecision.Target!, decision.Target!))
            return Once(key, new("Network profile unchanged", "Automatic switching settings, the network or the scheduled time changed during the check. Nothing was switched."));

        var result = await _service.ApplySwitchAsync(ready, wideningConfirmed: false,
            schedule?.Enabled == true ? "Scheduled switch" : "Automatic switch", cancellationToken).ConfigureAwait(false);
        if (!result.Success)
            return Once(key, new("Network profile unchanged", $"{decision.Message} Staying on \"{active}\": {result.Message}"));
        _lastNotified = null;
        ProfileChanged?.Invoke();
        return new("Network profile switched",
            $"{decision.Message} Switched from \"{active}\"; the preview found no widening or uncertainty. Undo it from Network profiles.");
    }

    internal static AutoSwitchDecision ScheduleDecision(ProfileSchedule schedule, NetworkContext context, string active, DateTime now, TimeZoneInfo zone)
    {
        if (schedule.Validate() is { } error)
            return new(AutoSwitchAction.Stay, null, $"The schedule is invalid: {error}");
        if (zone.IsAmbiguousTime(now) || zone.IsInvalidTime(now))
            return new(AutoSwitchAction.Stay, null, "The local time is ambiguous or invalid, so the schedule is paused.");
        if (!schedule.Contains(now))
            return new(AutoSwitchAction.None, null, string.Empty);
        if (!context.IsUnambiguous)
            return new(AutoSwitchAction.Stay, null, $"The scheduled switch is paused. {context.Summary}");
        if (TinyWallPolicySummary.IsActiveName(schedule.Target, active))
            return new(AutoSwitchAction.None, schedule.Target, string.Empty);
        return new(AutoSwitchAction.Consider, schedule.Target, $"The current schedule is set to use \"{schedule.Target}\".");
    }

    private NetworkProfileNotification? Once(string key, NetworkProfileNotification notification)
    {
        if (key == _lastNotified)
            return null;
        _lastNotified = key;
        return notification;
    }

    public void Dispose()
    {
        Stop();
        _timer.Dispose();
    }
}

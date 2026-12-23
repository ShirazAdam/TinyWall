using ModernTinyWall.Models;
using System;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;

namespace ModernTinyWall.Services;

internal sealed record NetworkProfileNotification(string Title, string Message);

/// <summary>
/// Opt-in automatic profile switching. When the network changes (and about once a minute) it checks the Windows network
/// against the user's category mappings. Switches identified as widening or uncertain are only suggested, and ambiguous,
/// unknown or VPN networks keep the current profile. The preview does not establish effective firewall behaviour.
/// </summary>
internal sealed class NetworkProfileMonitor : IDisposable
{
    private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private readonly NetworkProfilesService _service;
    private readonly IOptionsService _options;
    private readonly Timer _timer;
    private int _running;
    private string? _lastNotified;
    private bool _started;

    public NetworkProfileMonitor(NetworkProfilesService service, IOptionsService options)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(options);
        _service = service;
        _options = options;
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
        if (!options.NetworkProfileAutoSwitch)
        {
            _lastNotified = null;
            return null;
        }

        var overview = await _service.GetOverviewAsync(cancellationToken).ConfigureAwait(false);
        // Without the service settings nothing can be switched or compared, and the network view says why.
        if (overview.Policy is null)
            return null;
        var active = overview.Policy.ActiveProfileName;
        var decision = AutoSwitchDecider.Decide(true, options.NetworkProfileMappings, overview.Context, active);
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
        if (ready.Plan.Widens)
            return Once(key, new("Review network profile",
                $"{decision.Message} Switching from \"{active}\" may allow more traffic or cannot be proven safe, so it was not done automatically. Open Network profiles to review it."));

        var result = await _service.ApplySwitchAsync(ready, wideningConfirmed: false, "Automatic switch", cancellationToken).ConfigureAwait(false);
        if (!result.Success)
            return Once(key, new("Network profile unchanged", $"{decision.Message} Staying on \"{active}\": {result.Message}"));
        _lastNotified = null;
        ProfileChanged?.Invoke();
        return new("Network profile switched",
            $"{decision.Message} Switched from \"{active}\"; the preview found no widening or uncertainty. Undo it from Network profiles.");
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

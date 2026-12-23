using ModernTinyWall.Models;
using ModernTinyWall.TinyWall;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ModernTinyWall.Services;

internal interface IServiceSettingsClient
{
    MessageType GetServerConfig(out ServerConfiguration? serverConfig, out ServerState? serverState, ref Guid clientChangeset);
    TwMessage SetServerConfig(ServerConfiguration serverConfig, Guid clientChangeset);
}

internal sealed class ControllerSettingsClient : IServiceSettingsClient
{
    private readonly Controller _controller = new("TinyWallController");

    public MessageType GetServerConfig(out ServerConfiguration? serverConfig, out ServerState? serverState, ref Guid clientChangeset) =>
        _controller.GetServerConfig(out serverConfig, out serverState, ref clientChangeset);

    public TwMessage SetServerConfig(ServerConfiguration serverConfig, Guid clientChangeset) =>
        _controller.SetServerConfig(serverConfig, clientChangeset);
}

internal sealed record NetworkProfilesOverview(
    WindowsNetworkSnapshot Windows,
    NetworkContext Context,
    TinyWallPolicySummary? Policy,
    string? PolicyUnavailable);

internal sealed record ProfileSwitchPreview(ProfileSwitchPlan Plan, Guid Changeset, byte[] Snapshot);

internal sealed record ProfilePreviewResult(ProfileSwitchPreview? Preview, string? Failure);

internal sealed record ProfileOperationResult(bool Success, string Message, bool HasWarning = false, bool NeedsReview = false);

internal sealed record ProfileUndoPreview(Guid Id, string Text, bool Widens, string? Refusal)
{
    public bool IsAllowed => Refusal is null;
}

/// <summary>
/// Combines the Windows view of connected networks with what the TinyWall service currently applies, and changes stored
/// TinyWall profiles only through the service's guarded settings update: every write is checked against the settings
/// revision that was previewed, recorded with its full before and after settings, and undoable only while unchanged since.
/// </summary>
internal sealed class NetworkProfilesService
{
    private readonly IServiceSettingsClient _client;
    private readonly Func<WindowsNetworkSnapshot> _readNetworks;
    private readonly ProfileChangeHistory _history;
    private readonly Func<DateTime> _now;
    private readonly Func<DateTime> _lastBoot;

    public NetworkProfilesService()
        : this(new ControllerSettingsClient(), WindowsNetworkReader.Read,
            new ProfileChangeHistory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModernTinyWall", "profile-change-history.json")),
            () => DateTime.Now, () => DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64))
    {
    }

    internal NetworkProfilesService(IServiceSettingsClient client, Func<WindowsNetworkSnapshot> readNetworks,
        ProfileChangeHistory history, Func<DateTime> now, Func<DateTime> lastBoot)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(readNetworks);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(now);
        ArgumentNullException.ThrowIfNull(lastBoot);
        _client = client;
        _readNetworks = readNetworks;
        _history = history;
        _now = now;
        _lastBoot = lastBoot;
    }

    public Task<WindowsNetworkSnapshot> ReadNetworksAsync(CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        try
        {
            return _readNetworks();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return WindowsNetworkSnapshot.Failed(ex.Message);
        }
    }, cancellationToken);

    public Task<ProfilePreviewResult> PreviewSwitchAsync(string target, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (config, state, changeset, failure) = ReadSettings();
        if (config is null)
            return new ProfilePreviewResult(null, failure);
        var plan = ProfileSwitchPlanner.Plan(config, state, target, _now(), _lastBoot());
        return plan.IsAllowed
            ? new ProfilePreviewResult(new ProfileSwitchPreview(plan, changeset, Snapshot(config)), null)
            : new ProfilePreviewResult(null, plan.Refusal);
    }, cancellationToken);

    /// <summary>
    /// Applies a previewed switch only if the service settings are exactly those previewed. A switch that widens access is
    /// refused unless <paramref name="wideningConfirmed"/> records the user's explicit acknowledgement.
    /// </summary>
    public Task<ProfileOperationResult> ApplySwitchAsync(ProfileSwitchPreview preview, bool wideningConfirmed, string kind = "Switch",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preview);
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (config, state, changeset, failure) = ReadSettings();
            if (config is null)
                return new ProfileOperationResult(false, $"{failure} Nothing was switched.");
            if (changeset != preview.Changeset || !Snapshot(config).AsSpan().SequenceEqual(preview.Snapshot))
                return new ProfileOperationResult(false, "TinyWall settings changed after the preview, so nothing was switched. Preview the switch again.", NeedsReview: true);
            var now = _now();
            var lastBoot = _lastBoot();
            var plan = ProfileSwitchPlanner.Plan(config, state, preview.Plan.ToProfile, now, lastBoot);
            if (!plan.IsAllowed)
                return new ProfileOperationResult(false, plan.Refusal!, NeedsReview: true);
            if (plan.Describe() != preview.Plan.Describe())
                return new ProfileOperationResult(false, "What the switch would change is different from the preview (for example, a temporary rule has expired), so nothing was switched. Preview the switch again.", NeedsReview: true);
            if (plan.Widens && !wideningConfirmed)
                return new ProfileOperationResult(false, $"Switching to \"{plan.ToProfile}\" may allow more traffic or cannot be proven safe, so it needs your explicit confirmation. Nothing was switched.", NeedsReview: true);
            var before = Snapshot(config);
            ProfileSwitchPlanner.Apply(config, plan.ToProfile, now, lastBoot);
            cancellationToken.ThrowIfCancellationRequested();
            return Save(kind, plan.Describe(), config, changeset, before, $"Switched to \"{plan.ToProfile}\".");
        }, cancellationToken);
    }

    public Task<ProfileOperationResult> CreateProfileAsync(string name, bool copyActive, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (config, _, changeset, failure) = ReadSettings();
        if (config is null)
            return new ProfileOperationResult(false, $"{failure} No profile was created.");
        if (ProfileSwitchPlanner.ValidateNewName(config, name) is { } invalid)
            return new ProfileOperationResult(false, invalid);
        var before = Snapshot(config);
        var profile = ProfileSwitchPlanner.CreateProfile(config, name, copyActive);
        config.Profiles.Add(profile);
        var summary = copyActive
            ? $"Created stored profile \"{profile.ProfileName}\" from the permanent rules and settings of \"{config.ActiveProfileName}\" ({profile.AppExceptions.Count} rules). It is not active, so traffic is unchanged."
            : $"Created empty stored profile \"{profile.ProfileName}\" (no rules, no special profiles, local subnet blocked). It is not active, so traffic is unchanged.";
        return Save("Create", summary, config, changeset, before, $"Created \"{profile.ProfileName}\".");
    }, cancellationToken);

    public Task<ProfileOperationResult> DeleteProfileAsync(string name, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (config, _, changeset, failure) = ReadSettings();
        if (config is null)
            return new ProfileOperationResult(false, $"{failure} No profile was deleted.");
        if (TinyWallPolicySummary.IsActiveName(name, config.ActiveProfileName))
            return new ProfileOperationResult(false, "The active profile cannot be deleted. Switch to another profile first.");
        var profile = ProfileSwitchPlanner.Find(config, name, out var matches);
        if (profile is null || matches != 1)
            return new ProfileOperationResult(false, $"The stored profile \"{name}\" could not be identified. Refresh and try again.", NeedsReview: true);
        var before = Snapshot(config);
        config.Profiles.Remove(profile);
        return Save("Delete", $"Deleted stored profile \"{profile.ProfileName}\" ({profile.AppExceptions.Count} rules). It was not active, so traffic is unchanged.",
            config, changeset, before, $"Deleted \"{profile.ProfileName}\".");
    }, cancellationToken);

    public Task<IReadOnlyList<ProfileChangeRecord>> GetHistoryAsync(CancellationToken cancellationToken = default) =>
        Task.Run(_history.Read, cancellationToken);

    public Task<ProfileUndoPreview> PreviewUndoAsync(Guid id, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var record = _history.Peek(id);
            return CheckUndo(id, record.Before, record.After, record.Changeset).Preview;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return new ProfileUndoPreview(id, string.Empty, false, $"Undo is unavailable: {ex.Message}");
        }
    }, cancellationToken);

    public Task<ProfileOperationResult> UndoAsync(Guid id, string previewText, bool wideningConfirmed, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sent = false;
        try
        {
            var record = _history.StartUndo(id);
            var (preview, previous, changeset) = CheckUndo(id, record.Before, record.After, record.Changeset);
            if (!preview.IsAllowed || previous is null)
            {
                _history.FinishUndo(id, ProfileChangeHistory.Applied);
                return new ProfileOperationResult(false, $"{preview.Refusal} Nothing was undone.", NeedsReview: true);
            }

            if (preview.Text != previewText || (preview.Widens && !wideningConfirmed))
            {
                _history.FinishUndo(id, ProfileChangeHistory.Applied);
                return new ProfileOperationResult(false, "The undo needs a fresh review and confirmation. Nothing was undone.", NeedsReview: true);
            }

            sent = true;
            var update = _client.SetServerConfig(previous, changeset);
            var succeeded = update is TwMessagePutSettings { Warning: false };
            _history.FinishUndo(id, succeeded ? ProfileChangeHistory.Undone
                : update.Type == MessageType.RESPONSE_LOCKED ? ProfileChangeHistory.Applied
                : update is TwMessagePutSettings { Warning: true } ? ProfileChangeHistory.Conflict
                : ProfileChangeHistory.UndoOutcomeUnknown);
            return succeeded
                ? new ProfileOperationResult(true, "Profile change undone.")
                : new ProfileOperationResult(false, update.Type == MessageType.RESPONSE_LOCKED
                    ? "Modern TinyWall is locked, so nothing was undone."
                    : "Undo could not be confirmed; refresh before taking further action.", NeedsReview: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return new ProfileOperationResult(false, sent
                ? $"Undo may have reached the service but could not be confirmed; refresh before retrying: {ex.Message}"
                : $"Undo could not be completed safely; no update was sent: {ex.Message}", NeedsReview: true);
        }
    }, cancellationToken);

    private (ProfileUndoPreview Preview, ServerConfiguration? Previous, Guid Changeset) CheckUndo(Guid id, byte[] before, byte[] after, Guid recordedChangeset)
    {
        ProfileUndoPreview Refuse(string reason) => new(id, string.Empty, false, reason);
        var (current, state, changeset, failure) = ReadSettings();
        if (current is null)
            return (Refuse(failure!), null, Guid.Empty);
        if (changeset != recordedChangeset || !Snapshot(current).AsSpan().SequenceEqual(after))
            return (Refuse("TinyWall settings have changed since this profile change, so undo is unavailable."), null, Guid.Empty);
        var previous = SerialisationHelper.Deserialise(before, new ServerConfiguration());
        if (string.IsNullOrEmpty(previous.ActiveProfileName))
            return (Refuse("The saved settings have no active profile."), null, Guid.Empty);
        var restoredActive = ProfileSwitchPlanner.ActiveOrEmpty(previous);
        var now = _now();
        var lastBoot = _lastBoot();
        if (restoredActive.AppExceptions.Any(rule => ProfileSwitchPlanner.IsStaleTemporary(rule, now, lastBoot)))
            return (Refuse($"The saved \"{restoredActive.ProfileName}\" profile contains temporary rules that have expired or predate the last restart, so restoring it could revive them."), null, Guid.Empty);
        if (state?.Mode == FirewallMode.Learning && !TinyWallPolicySummary.IsActiveName(previous.ActiveProfileName, current.ActiveProfileName))
            return (Refuse("TinyWall is in auto-learn mode. Leave auto-learn mode before changing the active profile."), null, Guid.Empty);

        var currentActive = ProfileSwitchPlanner.ActiveOrEmpty(current);
        var items = ProfileSwitchPlanner.Compare(currentActive, currentActive.AppExceptions, restoredActive, restoredActive.AppExceptions).ToList();
        foreach (var added in previous.Profiles.Where(profile => ProfileSwitchPlanner.Find(current, profile.ProfileName, out _) is null))
            items.Add(new(ProfileChangeEffect.Neutral, $"Restores stored profile \"{added.ProfileName}\""));
        foreach (var removed in current.Profiles.Where(profile => ProfileSwitchPlanner.Find(previous, profile.ProfileName, out _) is null))
            items.Add(new(ProfileChangeEffect.Neutral, $"Removes stored profile \"{removed.ProfileName}\""));
        var plan = new ProfileSwitchPlan(current.ActiveProfileName, previous.ActiveProfileName, items, [], null);
        var text = "Restore the TinyWall settings from before this profile change.\n" + plan.Describe()
            .Replace($"Switch the active TinyWall profile from \"{current.ActiveProfileName}\" to \"{previous.ActiveProfileName}\".\n", string.Empty);
        return (new ProfileUndoPreview(id, text, plan.Widens, null), previous, changeset);
    }

    private ProfileOperationResult Save(string kind, string summary, ServerConfiguration config, Guid changeset, byte[] before, string successMessage)
    {
        Guid historyId;
        try
        {
            historyId = _history.Begin(kind, before, summary);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return new ProfileOperationResult(false, $"Could not prepare profile change history, so no settings were saved: {ex.Message}");
        }

        TwMessage response;
        try
        {
            response = _client.SetServerConfig(config, changeset);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            TryComplete(historyId, ProfileChangeHistory.OutcomeUnknown);
            return new ProfileOperationResult(false, $"The change may have reached the service but could not be confirmed ({ex.Message}). Refresh before retrying.", NeedsReview: true);
        }

        var result = response switch
        {
            TwMessagePutSettings { Warning: true } => new ProfileOperationResult(false, "TinyWall settings changed while this was being saved, so nothing was changed. Refresh and try again.", NeedsReview: true),
            TwMessagePutSettings => new ProfileOperationResult(true, successMessage),
            _ when response.Type == MessageType.RESPONSE_LOCKED => new ProfileOperationResult(false, "Modern TinyWall is locked. Unlock it before changing profiles."),
            _ when response.Type == MessageType.COM_ERROR => new ProfileOperationResult(false, "Could not contact the TinyWall service; the outcome is unknown. Refresh before retrying.", NeedsReview: true),
            _ => new ProfileOperationResult(false, $"The TinyWall service did not apply the change (response: {response.Type}). Refresh before retrying.", NeedsReview: true)
        };

        try
        {
            if (response is TwMessagePutSettings { Warning: false } saved)
            {
                if (saved.Changeset == Guid.Empty)
                {
                    _history.Complete(historyId, ProfileChangeHistory.AppliedNoUndo);
                    result = result with { Message = $"{result.Message} The service did not provide a verifiable revision, so undo is unavailable.", HasWarning = true };
                }
                else
                {
                    _history.Complete(historyId, ProfileChangeHistory.Applied, saved.Changeset, Snapshot(saved.Config));
                }
            }
            else
            {
                var rejected = response is TwMessagePutSettings { Warning: true } || response.Type == MessageType.RESPONSE_LOCKED;
                _history.Complete(historyId, rejected ? ProfileChangeHistory.NotApplied : ProfileChangeHistory.OutcomeUnknown);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return result with { Message = $"{result.Message} Profile change history could not be finalised, so undo is unavailable: {ex.Message}", HasWarning = true };
        }

        return result;
    }

    private void TryComplete(Guid id, string status)
    {
        try
        {
            _history.Complete(id, status);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            // The entry stays "Preparing", which is never offered for undo.
        }
    }

    private static byte[] Snapshot(ServerConfiguration config) => SerialisationHelper.Serialise(config);

    public Task<NetworkProfilesOverview> GetOverviewAsync(CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        WindowsNetworkSnapshot networks;
        try
        {
            networks = _readNetworks();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            networks = WindowsNetworkSnapshot.Failed(ex.Message);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var context = NetworkContextAnalyser.Assess(networks);
        var (config, state, _, failure) = ReadSettings();
        return config is null
            ? new NetworkProfilesOverview(networks, context, null, failure)
            : new NetworkProfilesOverview(networks, context, TinyWallPolicySummary.Build(config, state), null);
    }, cancellationToken);

    private (ServerConfiguration? Config, ServerState? State, Guid Changeset, string? Failure) ReadSettings()
    {
        var changeset = Guid.Empty;
        MessageType response;
        ServerConfiguration? config;
        ServerState? state;
        try
        {
            response = _client.GetServerConfig(out config, out state, ref changeset);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (null, null, Guid.Empty, $"The TinyWall service could not be contacted ({ex.Message}).");
        }

        if (response == MessageType.GET_SETTINGS && config is not null && !string.IsNullOrEmpty(config.ActiveProfileName))
            return (config, state, changeset, null);
        return (null, null, Guid.Empty, response switch
        {
            MessageType.RESPONSE_LOCKED => "Modern TinyWall is locked. Unlock it to see the TinyWall profiles.",
            MessageType.COM_ERROR => "The TinyWall service could not be contacted.",
            _ => "The TinyWall service settings could not be read."
        });
    }
}

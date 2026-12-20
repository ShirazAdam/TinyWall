using ModernTinyWall.TinyWall;
using ModernTinyWall.Exceptions.Resources;
using ModernTinyWall.Windows;
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ModernTinyWall.Exceptions;

public sealed class TinyWallExceptionStore : ITinyWallExceptionStore
{
    private readonly IExceptionSettingsClient _controller;
    private readonly IRuleChangeReviewer? _reviewer;
    private readonly RuleChangeHistory? _history;

    public TinyWallExceptionStore()
        : this(new ExceptionSettingsClient(new Controller("TinyWallController")))
    {
    }

    public TinyWallExceptionStore(Controller controller)
        : this(new ExceptionSettingsClient(controller))
    {
    }

    public TinyWallExceptionStore(IRuleChangeReviewer reviewer, string historyPath)
        : this(new ExceptionSettingsClient(new Controller("TinyWallController")), reviewer, historyPath)
    {
    }

    internal TinyWallExceptionStore(IExceptionSettingsClient controller, IRuleChangeReviewer? reviewer = null, string? historyPath = null)
    {
        ArgumentNullException.ThrowIfNull(controller);

        _controller = controller;
        _reviewer = reviewer;
        _history = historyPath is null ? null : new RuleChangeHistory(historyPath);
        if ((_reviewer is null) != (_history is null))
            throw new ArgumentException("Rule review and history must be configured together.");
    }

    public Task<IReadOnlyList<RuleChangeRecord>> GetRuleChangeHistoryAsync(CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<RuleChangeRecord>>(() =>
        {
            var candidates = (_history ?? throw new InvalidOperationException("Rule history is unavailable.")).Read();
            if (!candidates.Any(item => item.Record.Status == "Applied"))
                return candidates.Select(item => item.Record).ToArray();
            cancellationToken.ThrowIfCancellationRequested();
            var revision = Guid.Empty;
            var response = _controller.GetServerConfig(out var current, out _, ref revision);
            var currentBytes = response == MessageType.GET_SETTINGS && current is not null ? Snapshot(current) : null;
            return candidates.Select(item =>
            {
                if (item.Record.Status != "Applied")
                    return item.Record;
                if (currentBytes is null)
                    return item.Record with { UndoAvailability = "Service unavailable; undo cannot be verified." };
                if (item.Changeset == Guid.Empty || revision != item.Changeset || !currentBytes.SequenceEqual(item.After))
                    return item.Record with { UndoAvailability = "Service settings have changed; undo is unavailable." };
                var previous = SerialisationHelper.Deserialise(item.Before, new ServerConfiguration());
                if (previous.Profiles.SelectMany(profile => profile.AppExceptions).Any(IsExpiredTemporaryException))
                    return item.Record with { UndoAvailability = "The saved settings contain an expired temporary exception." };
                return item.Record with { CanUndo = true, UndoAvailability = "Verified against current service settings; checked again when undo is applied." };
            }).ToArray();
        }, cancellationToken);

    public Task<ExceptionMutationResult> UndoRuleChangeAsync(Guid changeId, CancellationToken cancellationToken = default) =>
        Task.Run(() => UndoRuleChange(changeId, cancellationToken), cancellationToken);

    public Task<RuleBackupExportResult> ExportRuleBackupAsync(IReadOnlyCollection<Guid> exceptionIds, IReadOnlyDictionary<Guid, string> tags,
        string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(exceptionIds);
        ArgumentNullException.ThrowIfNull(tags);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var ids = exceptionIds.ToHashSet();
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ids.Count == 0)
                return new RuleBackupExportResult(false, "Select at least one exception to back up.");

            var changeset = Guid.Empty;
            var response = _controller.GetServerConfig(out var config, out _, ref changeset);
            if (response != MessageType.GET_SETTINGS || config is null)
                return new RuleBackupExportResult(false, ExceptionStoreStrings.CouldNotLoadSettings);
            var selected = config.ActiveProfile.AppExceptions.Where(ex => ids.Contains(ex.Id)).ToArray();
            if (selected.Length != ids.Count)
                return new RuleBackupExportResult(false, "The selected exceptions have changed. Refresh and try again.");

            var exported = selected.Where(ex => ex.Timer == AppExceptionTimer.Permanent).ToArray();
            var skipped = selected.Length - exported.Length;
            if (exported.Length == 0)
                return new RuleBackupExportResult(false, "Only temporary allowances were selected; they are not backed up because their expiry cannot be carried over.", 0, skipped);

            var content = RuleBackup.Write(config.ActiveProfileName,
                exported.Select(ex => (ex, tags.TryGetValue(ex.Id, out var value) ? RuleBackup.NormaliseTags(value) : string.Empty)), DateTime.UtcNow);
            cancellationToken.ThrowIfCancellationRequested();
            var temporaryPath = filePath + ".tmp";
            try
            {
                File.WriteAllBytes(temporaryPath, content);
                File.Move(temporaryPath, filePath, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new RuleBackupExportResult(false, $"Could not write the rule backup: {ex.Message}");
            }
            finally
            {
                try { File.Delete(temporaryPath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }

            var message = $"Backed up {exported.Length} rule{(exported.Length == 1 ? string.Empty : "s")} from profile \"{config.ActiveProfileName}\".";
            if (skipped > 0)
                message += $" {skipped} temporary allowance{(skipped == 1 ? " was" : "s were")} not included.";
            return new RuleBackupExportResult(true, message, exported.Length, skipped);
        }, cancellationToken);
    }

    public Task<RuleImportPreview> PreviewRuleImportAsync(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (new FileInfo(filePath).Length > RuleBackup.MaxFileBytes)
                throw new InvalidDataException("The rule backup is too large.");
            var document = RuleBackup.Read(File.ReadAllBytes(filePath));

            var changeset = Guid.Empty;
            var response = _controller.GetServerConfig(out var config, out _, ref changeset);
            if (response != MessageType.GET_SETTINGS || config is null)
                throw new InvalidOperationException(ExceptionStoreStrings.CouldNotLoadSettings);

            return new RuleImportPreview(document.SourceProfile, document.CreatedUtc, RuleBackup.Plan(config.ActiveProfile, document.Entries))
            {
                Entries = document.Entries,
                Changeset = changeset,
                Baseline = RuleBackup.Baseline(config.ActiveProfile)
            };
        }, cancellationToken);
    }

    public Task<RuleImportResult> ApplyRuleImportAsync(RuleImportPreview preview, bool replaceConflicts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preview);
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var noTags = new Dictionary<Guid, string>();
            var count = preview.AddCount + (replaceConflicts ? preview.ConflictCount : 0);
            if (count == 0)
                return new RuleImportResult(false, "Nothing to import; no settings were saved.", noTags);

            var changeset = Guid.Empty;
            var response = _controller.GetServerConfig(out var config, out _, ref changeset);
            if (response != MessageType.GET_SETTINGS || config is null)
                return new RuleImportResult(false, ExceptionStoreStrings.CouldNotLoadSettings, noTags);
            if (changeset != preview.Changeset || RuleBackup.Baseline(config.ActiveProfile) != preview.Baseline)
                return new RuleImportResult(false, "Rules changed after the preview was created; no settings were saved. Preview the import again.", noTags);

            var before = Snapshot(config);
            var tags = RuleBackup.Apply(config, preview.Entries, preview.Items, replaceConflicts);
            cancellationToken.ThrowIfCancellationRequested();
            var replaced = replaceConflicts ? preview.ConflictCount : 0;
            var saved = SaveExceptions(config, changeset,
                $"Imported {count} rule{(count == 1 ? string.Empty : "s")}{(replaced > 0 ? $", replacing existing rules for {replaced}" : string.Empty)}.",
                before, cancellationToken, alreadyReviewed: true);
            if (!saved.Success)
                return new RuleImportResult(false, saved.Message, noTags, saved.HasWarning);
            if (tags.Count == 0)
                return new RuleImportResult(true, saved.Message, noTags, saved.HasWarning);

            var verifyChangeset = Guid.Empty;
            if (_controller.GetServerConfig(out var current, out _, ref verifyChangeset) != MessageType.GET_SETTINGS || current is null)
                return new RuleImportResult(true, $"{saved.Message} Tags were not restored because the imported rules could not be verified.", noTags, true);
            var confirmed = current.ActiveProfile.AppExceptions.Select(ex => ex.Id).ToHashSet();
            var restored = tags.Where(pair => confirmed.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value);
            return restored.Count == tags.Count
                ? new RuleImportResult(true, saved.Message, restored, saved.HasWarning)
                : new RuleImportResult(true, $"{saved.Message} Tags for {tags.Count - restored.Count} rule{(tags.Count - restored.Count == 1 ? string.Empty : "s")} were not restored because the service changed their identity.", restored, true);
        }, cancellationToken);
    }

    public Task<IReadOnlyList<ExceptionRow>> GetExceptionsAsync(ExceptionQuery query, CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<ExceptionRow>>(() => BuildExceptions(query, cancellationToken), cancellationToken);
    }

    public Task<ExceptionMutationResult> AddExceptionAsync(ExceptionEditRequest request, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => MutateExceptions(config => config.ActiveProfile.AppExceptions.Add(CreateException(request)), ExceptionStoreStrings.ExceptionAdded, cancellationToken), cancellationToken);
    }

    public Task<ExceptionMutationResult> AddExecutableExceptionsAsync(string executablePath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => MutateExceptions(config =>
        {
            config.ActiveProfile.AddExceptions(AppExceptionFactory.CreateForExecutable(executablePath));
        }, ExceptionStoreStrings.ExecutableExceptionsAdded, cancellationToken), cancellationToken);
    }

    public Task<ExceptionMutationResult> AddServiceExceptionAsync(string executablePath, string serviceName, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => MutateExceptions(config =>
        {
            config.ActiveProfile.AddExceptions(AppExceptionFactory.CreateForService(executablePath, serviceName));
        }, ExceptionStoreStrings.ServiceExceptionAdded, cancellationToken), cancellationToken);
    }

    public Task<ExceptionMutationResult> AddPackageExceptionAsync(string packageSid, string displayName, string publisherId, string publisher, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => MutateExceptions(config =>
        {
            config.ActiveProfile.AddExceptions(AppExceptionFactory.CreateForPackage(packageSid, displayName, publisherId, publisher));
        }, ExceptionStoreStrings.PackageExceptionAdded, cancellationToken), cancellationToken);
    }

    public Task<ExceptionActionResult> PrepareEntryActionAsync(ExceptionEntryActionRequest request, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => PrepareEntryAction(request, cancellationToken), cancellationToken);
    }

    public Task<ExceptionMutationResult> ApplyEntryActionAsync(ExceptionEntryActionRequest request, bool replaceExisting, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => ApplyEntryAction(request, replaceExisting, cancellationToken), cancellationToken);
    }

    public Task<ExceptionMutationResult> UpdateExceptionAsync(Guid exceptionId, ExceptionEditRequest request, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => MutateExceptions(config =>
        {
            var index = config.ActiveProfile.AppExceptions.FindIndex(ex => ex.Id == exceptionId);
            if (index >= 0)
            {
                var updated = CreateException(request);
                updated.Id = exceptionId;
                config.ActiveProfile.AppExceptions[index] = updated;
            }
        }, ExceptionStoreStrings.ExceptionUpdated, cancellationToken), cancellationToken);
    }

    public Task<ExceptionMutationResult> RemoveExceptionAsync(Guid exceptionId, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => MutateExceptions(config => config.ActiveProfile.AppExceptions.RemoveAll(ex => ex.Id == exceptionId), ExceptionStoreStrings.ExceptionRemoved, cancellationToken), cancellationToken);
    }

    public Task<ExceptionMutationResult> RemoveExceptionsAsync(IReadOnlyCollection<Guid> exceptionIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(exceptionIds);
        var ids = exceptionIds.ToHashSet();
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ids.Count == 0)
                return new ExceptionMutationResult(false, "Select at least one exception to remove.");

            var changeset = Guid.Empty;
            var response = _controller.GetServerConfig(out var config, out _, ref changeset);
            if (response != MessageType.GET_SETTINGS || config is null)
                return new ExceptionMutationResult(false, ExceptionStoreStrings.CouldNotLoadSettings);
            if (config.ActiveProfile.AppExceptions.Count(ex => ids.Contains(ex.Id)) != ids.Count)
                return new ExceptionMutationResult(false, "The selected exceptions have changed. Refresh and try again.");
            var before = Snapshot(config);
            config.ActiveProfile.AppExceptions.RemoveAll(ex => ids.Contains(ex.Id));
            cancellationToken.ThrowIfCancellationRequested();
            return SaveExceptions(config, changeset, $"{ids.Count} selected exception{(ids.Count == 1 ? string.Empty : "s")} removed.", before, cancellationToken);
        }, cancellationToken);
    }

    public Task<ExceptionMutationResult> RemoveAllExceptionsAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() => MutateExceptions(config => config.ActiveProfile.AppExceptions.Clear(), ExceptionStoreStrings.AllExceptionsRemoved, cancellationToken), cancellationToken);
    }

    public Task<ExceptionMutationResult> ApplyFirewallPromptDecisionAsync(FirewallLogEntry entry, FirewallPromptDecision decision, CancellationToken cancellationToken = default)
    {
        return ApplyFirewallPromptDecisionAsync(entry, decision, AppExceptionTimer.FOR_5_MINUTES, cancellationToken);
    }

    public Task<ExceptionMutationResult> ApplyFirewallPromptDecisionAsync(
        FirewallLogEntry entry, FirewallPromptDecision decision, AppExceptionTimer temporaryDuration,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => ApplyFirewallPromptDecision(entry, decision, temporaryDuration, cancellationToken), cancellationToken);
    }

    private List<ExceptionRow> BuildExceptions(ExceptionQuery query, CancellationToken cancellationToken)
    {
        var changeset = Guid.Empty;
        var response = _controller.GetServerConfig(out var serviceConfig, out _, ref changeset);
        if (response != MessageType.GET_SETTINGS || serviceConfig is null)
            throw new InvalidOperationException(ExceptionStoreStrings.CouldNotLoadSettings);

        var rows = new List<ExceptionRow>();
        foreach (var exception in serviceConfig.ActiveProfile.AppExceptions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = ExceptionDescriptor.CreateRow(exception);

            if (!string.IsNullOrWhiteSpace(query.SearchText)
                && !row.Name.Contains(query.SearchText, StringComparison.CurrentCultureIgnoreCase)
                && !row.SubjectType.Contains(query.SearchText, StringComparison.CurrentCultureIgnoreCase)
                && !row.Details.Contains(query.SearchText, StringComparison.CurrentCultureIgnoreCase)
                && !row.Policy.Contains(query.SearchText, StringComparison.CurrentCultureIgnoreCase))
            {
                continue;
            }

            rows.Add(row);
        }

        return [.. rows.OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    private ExceptionMutationResult MutateExceptions(Action<ServerConfiguration> mutation, string successMessage, CancellationToken cancellationToken, bool alreadyReviewed = false)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var changeset = Guid.Empty;
        var response = _controller.GetServerConfig(out var serviceConfig, out _, ref changeset);
        if (response != MessageType.GET_SETTINGS || serviceConfig is null)
            return new ExceptionMutationResult(false, ExceptionStoreStrings.CouldNotLoadSettings);

        var before = Snapshot(serviceConfig);
        mutation(serviceConfig);
        cancellationToken.ThrowIfCancellationRequested();
        return SaveExceptions(serviceConfig, changeset, successMessage, before, cancellationToken, alreadyReviewed);
    }

    private static byte[] Snapshot(ServerConfiguration config) => SerialisationHelper.Serialise(config);

    private ExceptionMutationResult SaveExceptions(ServerConfiguration serviceConfig, Guid changeset, string successMessage, byte[] before, CancellationToken cancellationToken, bool alreadyReviewed = false)
    {
        Guid historyId = Guid.Empty;
        if (_history is not null && _reviewer is not null)
        {
            try
            {
                var previous = SerialisationHelper.Deserialise(before, new ServerConfiguration());
                var preview = RuleChangePreview.Describe(previous, serviceConfig);
                if (!alreadyReviewed && !_reviewer.Confirm(preview))
                    return new ExceptionMutationResult(false, "Rule change cancelled; no settings were saved.");
                cancellationToken.ThrowIfCancellationRequested();
                historyId = _history.Begin(before, preview);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                return new ExceptionMutationResult(false, $"Could not prepare rule history; no settings were saved: {ex.Message}");
            }
        }
        if (cancellationToken.IsCancellationRequested)
        {
            _history?.Complete(historyId, "Not applied");
            cancellationToken.ThrowIfCancellationRequested();
        }
        var updateResponse = _controller.SetServerConfig(serviceConfig, changeset);
        var result = updateResponse.Type switch
        {
            MessageType.PUT_SETTINGS when updateResponse is TwMessagePutSettings { Warning: true } =>
                new ExceptionMutationResult(false, "Settings changed while the exception was being saved. Please try again."),
            MessageType.PUT_SETTINGS when updateResponse is TwMessagePutSettings { Warning: false } =>
                new ExceptionMutationResult(true, successMessage),
            MessageType.RESPONSE_LOCKED => new ExceptionMutationResult(false, ExceptionStoreStrings.TinyWallLocked),
            MessageType.COM_ERROR => new ExceptionMutationResult(false, ExceptionStoreStrings.CouldNotContactService),
            MessageType.RESPONSE_ERROR => new ExceptionMutationResult(false, ExceptionStoreStrings.CouldNotUpdateExceptions),
            _ => new ExceptionMutationResult(false, ExceptionStoreStrings.UnexpectedServiceResponse(updateResponse.Type))
        };
        if (_history is not null)
        {
            try
            {
                if (updateResponse is TwMessagePutSettings { Warning: false } saved)
                {
                    if (saved.Changeset == Guid.Empty)
                    {
                        _history.Complete(historyId, "Applied; undo unavailable");
                        result = result with { Message = $"{result.Message} The service did not provide a verifiable revision; undo is unavailable.", HasWarning = true };
                    }
                    else
                        _history.Complete(historyId, "Applied", saved.Changeset, Snapshot(saved.Config));
                }
                else
                {
                    var rejected = updateResponse is TwMessagePutSettings { Warning: true } || updateResponse.Type == MessageType.RESPONSE_LOCKED;
                    _history.Complete(historyId, rejected ? "Not applied" : "Outcome unknown");
                    if (!rejected)
                        result = result with { Message = $"{result.Message} The service outcome could not be verified." };
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                return result with { Message = $"{result.Message} Rule history could not be finalised; undo is unavailable: {ex.Message}", HasWarning = true };
            }
        }
        return result;
    }

    private ExceptionMutationResult UndoRuleChange(Guid changeId, CancellationToken cancellationToken)
    {
        if (_history is null)
            return new ExceptionMutationResult(false, "Rule history is unavailable.");
        cancellationToken.ThrowIfCancellationRequested();
        var sent = false;
        try
        {
            var record = _history.StartUndo(changeId);
            var changeset = Guid.Empty;
            var response = _controller.GetServerConfig(out var current, out _, ref changeset);
            if (response != MessageType.GET_SETTINGS || current is null)
            {
                _history.FinishUndo(changeId, "Applied");
                return new ExceptionMutationResult(false, "Could not read the current service settings; no undo was attempted.");
            }
            if (changeset != record.Changeset || !Snapshot(current).SequenceEqual(record.After))
            {
                _history.FinishUndo(changeId, "Conflict");
                return new ExceptionMutationResult(false, "Settings changed since this rule change. Undo was refused to avoid overwriting them.");
            }
            var previous = SerialisationHelper.Deserialise(record.Before, new ServerConfiguration());
            if (previous.Profiles.SelectMany(profile => profile.AppExceptions).Any(IsExpiredTemporaryException))
            {
                _history.FinishUndo(changeId, "Conflict");
                return new ExceptionMutationResult(false, "Undo was refused because the saved settings contain an expired temporary exception.");
            }
            sent = true;
            var update = _controller.SetServerConfig(previous, changeset);
            var succeeded = update is TwMessagePutSettings { Warning: false };
            _history.FinishUndo(changeId, succeeded ? "Undone"
                : update is TwMessagePutSettings { Warning: true } ? "Conflict" : "Undo outcome unknown");
            return succeeded
                ? new ExceptionMutationResult(true, "Rule change undone.")
                : new ExceptionMutationResult(false, "Undo could not be confirmed; refresh service settings before taking further action.");
        }

        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return new ExceptionMutationResult(false, sent
                ? $"Undo may have reached the service but could not be confirmed; do not retry without checking settings: {ex.Message}"
                : $"Undo could not be completed safely; no update was sent: {ex.Message}");
        }
    }

    private static bool IsExpiredTemporaryException(FirewallExceptionV3 exception)
    {
        if (exception.Timer == AppExceptionTimer.Invalid)
            return true;
        var minutes = (int)exception.Timer;
        if (minutes <= 0)
            return false;
        try
        {
            return exception.CreationDate.AddMinutes(minutes) <= DateTime.Now;
        }
        catch (ArgumentOutOfRangeException)
        {
            return true;
        }
    }

    private ExceptionActionResult PrepareEntryAction(ExceptionEntryActionRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var validationMessage = ValidateEntryAction(request);
        if (validationMessage is not null)
            return new ExceptionActionResult(false, false, validationMessage);

        var changeset = Guid.Empty;
        var response = _controller.GetServerConfig(out var serviceConfig, out _, ref changeset);
        if (response != MessageType.GET_SETTINGS || serviceConfig is null)
            return new ExceptionActionResult(false, false, ExceptionStoreStrings.CouldNotLoadSettings);

        var subject = CreateSubject(request);
        var existing = FindExistingException(serviceConfig, subject);
        if (existing is null)
            return new ExceptionActionResult(true, false, string.Empty);

        return new ExceptionActionResult(
            true,
            true,
            ExceptionStoreStrings.ExistingExceptionPrompt(GetEntryKindDisplayName(request.Kind), ExceptionDescriptor.DescribePolicy(existing.Policy).ToLowerInvariant(), GetPolicyDisplayName(request.Policy).ToLowerInvariant()),
            ExceptionDescriptor.DescribePolicy(existing.Policy));
    }

    private ExceptionMutationResult ApplyEntryAction(ExceptionEntryActionRequest request, bool replaceExisting, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var validationMessage = ValidateEntryAction(request);
        if (validationMessage is not null)
            return new ExceptionMutationResult(false, validationMessage);

        var changeset = Guid.Empty;
        var response = _controller.GetServerConfig(out var serviceConfig, out _, ref changeset);
        if (response != MessageType.GET_SETTINGS || serviceConfig is null)
            return new ExceptionMutationResult(false, ExceptionStoreStrings.CouldNotLoadSettings);

        var before = Snapshot(serviceConfig);
        var subject = CreateSubject(request);
        var existing = FindExistingException(serviceConfig, subject);
        if (existing is not null && !replaceExisting)
            return new ExceptionMutationResult(false, ExceptionStoreStrings.ExceptionAlreadyExists);

        if (existing is not null)
            serviceConfig.ActiveProfile.AppExceptions.Remove(existing);

        serviceConfig.ActiveProfile.AppExceptions.Add(new FirewallExceptionV3(subject, CreatePolicy(request.Policy)));
        return SaveExceptions(serviceConfig, changeset, ExceptionStoreStrings.ExceptionApplied(GetPolicyDisplayName(request.Policy)), before, cancellationToken);
    }

    private ExceptionMutationResult ApplyFirewallPromptDecision(
        FirewallLogEntry entry, FirewallPromptDecision decision, AppExceptionTimer temporaryDuration,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!FirewallPromptValidation.TryGetDestination(entry, out var path, out var remoteAddress))
        {
            return new ExceptionMutationResult(false, ExceptionStoreStrings.CannotCreateConnectionRule);
        }

        if (decision == FirewallPromptDecision.DenyOnce)
            return new ExceptionMutationResult(true, ExceptionStoreStrings.ConnectionDeniedOnce);

        if (decision == FirewallPromptDecision.AllowOnce
            && temporaryDuration is not (AppExceptionTimer.FOR_5_MINUTES or AppExceptionTimer.FOR_30_MINUTES
                or AppExceptionTimer.FOR_1_HOUR or AppExceptionTimer.FOR_4_HOURS
                or AppExceptionTimer.FOR_9_HOURS or AppExceptionTimer.FOR_24_HOURS
                or AppExceptionTimer.UNTIL_REBOOT))
        {
            return new ExceptionMutationResult(false, "Choose a supported temporary allowance duration.");
        }

        var subject = new ExecutableSubject(path);
        var exception = decision switch
        {
            FirewallPromptDecision.DenyAlways => new FirewallExceptionV3(subject, HardBlockPolicy.Instance),
            FirewallPromptDecision.AllowAlways => CreateConnectionException(subject, entry, remoteAddress.ToString(), temporaryDuration: null, specificDestination: false),
            FirewallPromptDecision.AllowDestinationAlways => CreateConnectionException(subject, entry, remoteAddress.ToString(), temporaryDuration: null),
            FirewallPromptDecision.AllowOnce => CreateConnectionException(subject, entry, remoteAddress.ToString(), temporaryDuration),
            _ => throw new ArgumentOutOfRangeException(nameof(decision))
        };

        return MutateExceptions(
            config =>
            {
                if (decision is FirewallPromptDecision.AllowAlways or FirewallPromptDecision.AllowDestinationAlways)
                {
                    config.ActiveProfile.AppExceptions.RemoveAll(existing =>
                        existing.Policy is HardBlockPolicy &&
                        existing.Subject.SubjectType == SubjectType.Executable &&
                        existing.Subject is ExecutableSubject executable &&
                        string.Equals(PathMapper.Instance.ConvertPathIgnoreErrors(executable.ExecutablePath, PathFormat.Win32),
                            PathMapper.Instance.ConvertPathIgnoreErrors(subject.ExecutablePath, PathFormat.Win32),
                            StringComparison.OrdinalIgnoreCase));
                }
                config.ActiveProfile.AddExceptions([exception]);
            },
            decision switch
            {
                FirewallPromptDecision.AllowOnce => $"Connection allowance saved for {DescribeDuration(temporaryDuration)}.",
                FirewallPromptDecision.AllowAlways => ExceptionStoreStrings.ConnectionAllowedAlways,
                FirewallPromptDecision.AllowDestinationAlways => ExceptionStoreStrings.ConnectionDestinationAllowedAlways,
                FirewallPromptDecision.DenyAlways => ExceptionStoreStrings.ConnectionDeniedAlways,
                _ => throw new ArgumentOutOfRangeException(nameof(decision))
            },
            cancellationToken,
            alreadyReviewed: true);
    }

    private static FirewallExceptionV3 CreateConnectionException(
        ExecutableSubject subject, FirewallLogEntry entry, string remoteAddress,
        AppExceptionTimer? temporaryDuration, bool specificDestination = true)
    {
        var exception = new FirewallExceptionV3(subject, new RuleListPolicy
        {
            Rules =
            [
                new RuleDef(Guid.Empty, "Connection prompt allow", subject, RuleAction.Allow, RuleDirection.Out, specificDestination ? entry.Protocol : Protocol.Any, 0)
                {
                    RemoteAddresses = specificDestination ? remoteAddress : null,
                    RemotePorts = specificDestination && entry.RemotePort > 0 ? entry.RemotePort.ToString(System.Globalization.CultureInfo.InvariantCulture) : null
                }
            ]
        });

        if (temporaryDuration is { } duration)
            exception.Timer = duration;

        return exception;
    }

    private static string DescribeDuration(AppExceptionTimer duration) => duration switch
    {
        AppExceptionTimer.UNTIL_REBOOT => "until restart",
        AppExceptionTimer.FOR_5_MINUTES => "5 minutes",
        AppExceptionTimer.FOR_30_MINUTES => "30 minutes",
        AppExceptionTimer.FOR_1_HOUR => "1 hour",
        AppExceptionTimer.FOR_4_HOURS => "4 hours",
        AppExceptionTimer.FOR_9_HOURS => "9 hours",
        AppExceptionTimer.FOR_24_HOURS => "19 hours",
        _ => "the selected duration"
    };

    private static FirewallExceptionV3? FindExistingException(ServerConfiguration config, ExceptionSubject subject)
    {
        return config.ActiveProfile.AppExceptions.FirstOrDefault(exception => exception.Subject.Equals(subject));
    }

    private static ExceptionSubject CreateSubject(ExceptionEntryActionRequest request)
    {
        return request.Kind switch
        {
            ExceptionEntryKind.Service => new ServiceSubject(request.Details, request.Name),
            ExceptionEntryKind.Package => new AppContainerSubject(request.Details, request.Name, request.Publisher, request.PublisherId),
            _ => new ExecutableSubject(request.Details)
        };
    }

    private static string? ValidateEntryAction(ExceptionEntryActionRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
            return ExceptionStoreStrings.CannotApplyUnnamedItem(GetPolicyVerb(request.Policy));

        if (string.IsNullOrWhiteSpace(request.Details))
        {
            return request.Kind switch
            {
                ExceptionEntryKind.Service => ExceptionStoreStrings.CannotApplyServiceWithoutPath(GetPolicyVerb(request.Policy)),
                ExceptionEntryKind.Package => ExceptionStoreStrings.CannotApplyPackageWithoutSid(GetPolicyVerb(request.Policy)),
                _ => ExceptionStoreStrings.CannotApplyProcessWithoutPath(GetPolicyVerb(request.Policy))
            };
        }

        return null;
    }

    private static ExceptionPolicy CreatePolicy(ExceptionEntryPolicy policy)
    {
        return policy == ExceptionEntryPolicy.Block ? HardBlockPolicy.Instance : new TcpUdpPolicy(true);
    }

    private static string GetEntryKindDisplayName(ExceptionEntryKind kind)
    {
        return kind switch
        {
            ExceptionEntryKind.Service => "service",
            ExceptionEntryKind.Package => "package",
            _ => "process"
        };
    }

    private static string GetPolicyDisplayName(ExceptionEntryPolicy policy)
    {
        return policy == ExceptionEntryPolicy.Block ? "Blocked" : "Allowed";
    }

    private static string GetPolicyVerb(ExceptionEntryPolicy policy)
    {
        return policy == ExceptionEntryPolicy.Block ? "block" : "allow";
    }

    private static FirewallExceptionV3 CreateException(ExceptionEditRequest request)
    {
        ExceptionSubject subject = request.SubjectType switch
        {
            "Global" => GlobalSubject.Instance,
            "Service" => new ServiceSubject(request.Details, request.Name),
            "UWP app" => new AppContainerSubject(request.Details, request.Name, string.Empty, string.Empty),
            _ => new ExecutableSubject(request.Details)
        };

        ExceptionPolicy policy = request.Policy switch
        {
            "Hard block" => HardBlockPolicy.Instance,
            "TCP/UDP" => new TcpUdpPolicy(true)
            {
                AllowedRemoteTcpConnectPorts = request.RemoteTcpPorts,
                AllowedLocalTcpListenerPorts = request.LocalTcpPorts,
                AllowedRemoteUdpConnectPorts = request.RemoteUdpPorts,
                AllowedLocalUdpListenerPorts = request.LocalUdpPorts
            },
            _ => new UnrestrictedPolicy()
        };

        return new FirewallExceptionV3(subject, policy);
    }
}

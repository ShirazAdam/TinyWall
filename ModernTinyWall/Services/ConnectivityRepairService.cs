using ModernTinyWall.Exceptions;
using ModernTinyWall.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ModernTinyWall.Services;

internal sealed record RepairApplicationList(IReadOnlyList<RepairApplicationChoice> Choices, string? Unavailable);

internal sealed record RepairAnalysis(
    RepairEvidence Evidence,
    RepairExceptionReview? Review,
    string? ExceptionsUnavailable,
    string CoverageText);

/// <param name="NeedsRefresh">True when the page should reload its evidence because settings may have changed.</param>
/// <param name="UndoChangeId">The rule history record created by this change, when it could be identified with confidence.</param>
internal sealed record RepairApplyResult(
    bool Applied,
    bool NeedsRefresh,
    string Message,
    bool HasWarning,
    Guid? UndoChangeId);

/// <summary>
/// Reads the retained blocked-connection history and current exceptions, and applies a previewed rule through the existing
/// guarded exception store. It never changes firewall mode or decision semantics, and it never saves without a fresh check.
/// </summary>
internal sealed class ConnectivityRepairService
{
    private readonly ConnectionHistoryService _history;
    private readonly ITinyWallExceptionStore _exceptions;
    private readonly IOptionsService _options;
    private readonly Func<DateTimeOffset> _now;

    public ConnectivityRepairService(ConnectionHistoryService history, ITinyWallExceptionStore exceptions, IOptionsService options)
        : this(history, exceptions, options, () => DateTimeOffset.UtcNow)
    {
    }

    internal ConnectivityRepairService(
        ConnectionHistoryService history, ITinyWallExceptionStore exceptions, IOptionsService options, Func<DateTimeOffset> now)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(exceptions);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(now);
        _history = history;
        _exceptions = exceptions;
        _options = options;
        _now = now;
    }

    public string GetCoverageText() => _history.GetCoverageText();

    public async Task<RepairApplicationList> GetApplicationsAsync(RepairWindow window, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(window);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entries = await _history.GetEntriesAsync().ConfigureAwait(false);
            return new(RepairEvidenceBuilder.ListApplications(entries, window, _now()), null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new([], $"Connection history could not be read: {ex.Message}");
        }
    }

    public async Task<RepairAnalysis> AnalyseAsync(string application, RepairWindow window, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(application);
        ArgumentNullException.ThrowIfNull(window);
        var now = _now();
        var coverage = _history.GetCoverageText();
        RepairHistoryContext context;
        try
        {
            var options = await _options.LoadAsync().ConfigureAwait(false);
            context = new(options.CollectConnectionHistory,
                ConnectionHistoryService.NormaliseExclusions(options.ConnectionHistoryExcludedPaths), coverage);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            context = new(null, [], coverage);
        }

        IReadOnlyList<ConnectionHistoryEntry> entries = [];
        string? historyUnavailable = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            entries = await _history.GetEntriesAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            historyUnavailable = ex.Message;
        }

        var evidence = RepairEvidenceBuilder.Build(entries, application, window, now, context, historyUnavailable);
        try
        {
            var rows = await _exceptions.GetExceptionsAsync(new ExceptionQuery(string.Empty), cancellationToken).ConfigureAwait(false);
            return new(evidence, RepairExceptionReviewer.Review(evidence.Application.ExecutablePath, rows), null, coverage);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new(evidence, null, $"Exceptions could not be read: {ex.Message}", coverage);
        }
    }

    /// <summary>
    /// Saves the previewed rule only if the related exceptions are unchanged since <paramref name="reviewed"/>. The store then
    /// re-reads the service settings and the service rejects a save if they changed in the meantime.
    /// </summary>
    public async Task<RepairApplyResult> ApplyAsync(
        RepairAnalysis reviewed, RepairProposal proposal, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reviewed);
        ArgumentNullException.ThrowIfNull(proposal);
        var path = proposal.Scope.ExecutablePath;
        if (!string.Equals(reviewed.Evidence.Application.ExecutablePath, path, StringComparison.OrdinalIgnoreCase))
            return new(false, false, "The rule does not match the application that was reviewed, so nothing was saved.", false, null);
        if (reviewed.Review is not { } previous)
            return new(false, true, "The exceptions could not be read when this was reviewed, so nothing was saved. Refresh the review and try again.", false, null);

        RepairExceptionReview current;
        try
        {
            var rows = await _exceptions.GetExceptionsAsync(new ExceptionQuery(string.Empty), cancellationToken).ConfigureAwait(false);
            current = RepairExceptionReviewer.Review(path, rows);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new(false, true, $"Related exceptions could not be checked again ({ex.Message}), so nothing was saved.", false, null);
        }

        if (!string.Equals(current.Fingerprint, previous.Fingerprint, StringComparison.Ordinal))
            return new(false, true,
                "Related exceptions changed since this preview, so nothing was saved. The review has been refreshed; check it and preview the rule again before confirming.",
                false, null);
        var recheck = RepairProposalBuilder.Create(proposal.Scope, current, proposal.Duration);
        if (!recheck.IsAllowed)
            return new(false, true, recheck.Refusal, false, null);

        HashSet<Guid>? knownChanges = null;
        try
        {
            knownChanges = (await _exceptions.GetRuleChangeHistoryAsync(cancellationToken).ConfigureAwait(false))
                .Select(record => record.Id).ToHashSet();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The store reports an unusable history itself and refuses to save; undo is simply not located here.
        }

        var result = await _exceptions.ApplyFirewallPromptDecisionAsync(
            proposal.Entry, proposal.Decision, proposal.Duration.Timer, cancellationToken).ConfigureAwait(false);
        if (!result.Success)
            return new(false, true, result.Message, result.HasWarning, null);

        Guid? undo = null;
        if (knownChanges is not null)
        {
            try
            {
                var after = await _exceptions.GetRuleChangeHistoryAsync(CancellationToken.None).ConfigureAwait(false);
                undo = RepairUndo.FindAppliedChange(knownChanges, after, path)?.Id;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                undo = null;
            }
        }

        return new(true, true, result.Message, result.HasWarning, undo);
    }

    public Task<ExceptionMutationResult> UndoAsync(Guid changeId, CancellationToken cancellationToken = default) =>
        _exceptions.UndoRuleChangeAsync(changeId, cancellationToken);
}

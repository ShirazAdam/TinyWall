using ModernTinyWall.Exceptions;
using ModernTinyWall.Models;
using ModernTinyWall.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace ModernTinyWall.ViewModels;

internal enum RepairStatusSeverity
{
    Informational,
    Success,
    Warning,
    Error
}

internal sealed record RepairApplicationOption(RepairApplicationChoice Choice)
{
    internal string Identity => Choice.Application.Identity;

    public string Label => Choice.BlockedRecords == 0
        ? $"{Choice.Application.DisplayName} (no blocked records in this window)"
        : $"{Choice.Application.DisplayName} ({Choice.BlockedRecords:N0} blocked record{(Choice.BlockedRecords == 1 ? string.Empty : "s")}, " +
          $"last sampled {Choice.LastBlocked.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)})";
}

internal sealed record RepairBlockRow(RepairObservedBlock Block, string RuleStatus)
{
    public string Protocol => Block.Protocol;
    public string RemoteAddress => Block.RemoteAddress;
    public string RemotePort => Block.RemotePort;
    public string Direction => Block.Direction;
    public string Records => Block.SampledRecords.ToString("N0", CultureInfo.CurrentCulture);
    public DateTimeOffset FirstSampled => Block.FirstSampled;
    public DateTimeOffset LastSampled => Block.LastSampled;
    public string FirstSampledText => Block.FirstSampled.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
    public string LastSampledText => Block.LastSampled.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
}

internal sealed record RepairMatchRow(RepairExceptionMatch Match)
{
    public string Scope => Match.Kind switch
    {
        RepairMatchKind.Executable => "This executable",
        RepairMatchKind.Service => "Service in this executable (possible match)",
        _ => "All applications"
    };

    public string Name => Match.Row.Name;
    public string Policy => Match.Row.Policy;
    public string Duration => Match.Row.Duration;
    public string Note => Match.Note;
}

/// <summary>
/// Presentation state for the guided connectivity-repair page. It holds no WinUI types; the page renders it and asks for
/// confirmation before <see cref="ApplyAsync"/> is called.
/// </summary>
internal sealed class ConnectivityRepairPageViewModel
{
    internal const string NoSelectionPreview =
        "Select an observed destination above to preview the narrowest rule for it. Nothing is saved until you confirm it separately.";

    private readonly ConnectivityRepairService _service;
    private RepairAnalysis? _analysis;
    private RepairProposal? _proposal;
    private RepairBlockRow? _selectedBlock;
    private Guid? _undoChangeId;
    private int _version;
    private int _busy;

    public ConnectivityRepairPageViewModel(ConnectivityRepairService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
        CoverageText = service.GetCoverageText();
    }

    public event Action? Changed;

    public IReadOnlyList<RepairApplicationOption> Applications { get; private set; } = [];
    public RepairApplicationOption? SelectedApplication { get; private set; }
    public RepairWindow SelectedWindow { get; private set; } = RepairWindow.Default;
    public RepairDuration SelectedDuration { get; private set; } = RepairDuration.Default;
    public ObservableCollection<RepairBlockRow> Blocks { get; } = [];
    public ObservableCollection<RepairMatchRow> Matches { get; } = [];
    public ObservableCollection<string> Limitations { get; } = [];
    public ObservableCollection<string> ExceptionNotices { get; } = [];
    public string ApplicationsStatus { get; private set; } = "Loading applications with blocked records...";
    public string EvidenceSummary { get; private set; } = "Choose an application to review its blocked connections.";
    public string CoverageText { get; private set; }
    public string ExceptionsSummary { get; private set; } = string.Empty;
    public string PreviewText { get; private set; } = NoSelectionPreview;
    public string StatusMessage { get; private set; } = string.Empty;
    public RepairStatusSeverity StatusSeverity { get; private set; }
    public bool IsBusy => _busy > 0;
    public bool CanApply => _proposal is not null && !IsBusy;
    public bool HasUndo => _undoChangeId is not null;
    public bool CanUndo => HasUndo && !IsBusy;
    public RepairProposal? Proposal => _proposal;

    public string ConfirmationText => _proposal is null
        ? string.Empty
        : "Nothing has been saved yet. If you save, this rule is added to TinyWall's exceptions:\n\n" + _proposal.Preview +
          "\n\nBefore saving, TinyWall checks again that the related exceptions have not changed.";

    public async Task LoadAsync()
    {
        var version = ++_version;
        BeginBusy();
        try
        {
            var identity = SelectedApplication?.Identity;
            var list = await _service.GetApplicationsAsync(SelectedWindow);
            if (version != _version)
                return;
            var options = list.Choices.Select(choice => new RepairApplicationOption(choice)).ToList();
            if (identity is not null)
            {
                var current = options.FirstOrDefault(option => string.Equals(option.Identity, identity, StringComparison.OrdinalIgnoreCase));
                if (current is null)
                {
                    current = new RepairApplicationOption(new RepairApplicationChoice(RepairApplication.Classify(identity), 0, default));
                    options.Insert(0, current);
                }
                SelectedApplication = current;
            }

            Applications = options;
            CoverageText = _service.GetCoverageText();
            ApplicationsStatus = list.Unavailable ?? (list.Choices.Count == 0
                ? "No application has blocked records in this window. Connection history is opt-in and sampled, so this does not show that nothing was blocked."
                : $"{list.Choices.Count:N0} application{(list.Choices.Count == 1 ? string.Empty : "s")} with blocked records in this window.");
            await AnalyseAsync(version, keepStatus: true);
        }
        finally
        {
            EndBusy();
        }
    }

    public async Task SetWindowAsync(RepairWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (window == SelectedWindow)
            return;
        SelectedWindow = window;
        await LoadAsync();
    }

    /// <summary>
    /// Reviews an executable chosen from disk. It may have no blocked records; the exceptions that relate to it are still shown.
    /// </summary>
    public async Task SelectExecutableAsync(string executablePath)
    {
        var application = RepairApplication.Classify(executablePath);
        if (application.Kind != RepairIdentityKind.ExecutablePath)
        {
            SetStatus(RepairStatusSeverity.Error, "Choose an executable file by its full path.");
            Changed?.Invoke();
            return;
        }

        SelectedApplication = new RepairApplicationOption(new RepairApplicationChoice(application, 0, default));
        _undoChangeId = null;
        ClearStatus();
        await LoadAsync();
    }

    public async Task SelectApplicationAsync(RepairApplicationOption? option)
    {
        if (ReferenceEquals(option, SelectedApplication))
            return;
        SelectedApplication = option;
        _undoChangeId = null;
        var version = ++_version;
        BeginBusy();
        try
        {
            await AnalyseAsync(version, keepStatus: false);
        }
        finally
        {
            EndBusy();
        }
    }

    public void SelectBlock(RepairBlockRow? row)
    {
        _selectedBlock = row;
        RebuildPreview();
        Changed?.Invoke();
    }

    public void SelectDuration(RepairDuration duration)
    {
        ArgumentNullException.ThrowIfNull(duration);
        SelectedDuration = duration;
        RebuildPreview();
        Changed?.Invoke();
    }

    public void NoteCancelled()
    {
        SetStatus(RepairStatusSeverity.Informational, "Cancelled. Nothing was saved.");
        Changed?.Invoke();
    }

    /// <param name="confirmed">The proposal the user confirmed; it is only saved if it is still the one being previewed.</param>
    public async Task ApplyAsync(RepairProposal confirmed)
    {
        ArgumentNullException.ThrowIfNull(confirmed);
        if (IsBusy)
            return;
        if (!ReferenceEquals(_proposal, confirmed) || _analysis is not { } reviewed)
        {
            SetStatus(RepairStatusSeverity.Error, "The preview changed while you were confirming it, so nothing was saved. Preview the rule again.");
            Changed?.Invoke();
            return;
        }

        var proposal = confirmed;
        var version = ++_version;
        BeginBusy();
        try
        {
            RepairApplyResult result;
            try
            {
                result = await _service.ApplyAsync(reviewed, proposal);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                result = new(false, true,
                    $"The change was not confirmed as saved ({ex.Message}). Check Rule change history in Exceptions before trying again.",
                    false, null);
            }

            _undoChangeId = result.UndoChangeId;
            var message = result.Message;
            if (result.Applied && result.UndoChangeId is null)
                message += " Modern TinyWall could not identify the history record for this change with confidence; use Rule change history in Exceptions to review or undo it.";
            SetStatus(result.Applied ? (result.HasWarning ? RepairStatusSeverity.Warning : RepairStatusSeverity.Success) : RepairStatusSeverity.Error, message);
            if (result.NeedsRefresh)
                await AnalyseAsync(version, keepStatus: true);
        }
        finally
        {
            EndBusy();
        }
    }

    public async Task UndoAsync()
    {
        if (IsBusy || _undoChangeId is not { } changeId)
            return;
        var version = ++_version;
        BeginBusy();
        try
        {
            ExceptionMutationResult result;
            try
            {
                result = await _service.UndoAsync(changeId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                result = new(false, $"The undo was not confirmed ({ex.Message}).");
            }

            _undoChangeId = null;
            SetStatus(result.Success ? RepairStatusSeverity.Success : RepairStatusSeverity.Error,
                result.Success ? result.Message : $"{result.Message} Review Rule change history in Exceptions.");
            await AnalyseAsync(version, keepStatus: true);
        }
        finally
        {
            EndBusy();
        }
    }

    private async Task AnalyseAsync(int version, bool keepStatus)
    {
        _selectedBlock = null;
        _proposal = null;
        if (SelectedApplication is not { } selected)
        {
            _analysis = null;
            ClearEvidence();
            EvidenceSummary = "Choose an application to review its blocked connections.";
            if (!keepStatus)
                ClearStatus();
            RebuildPreview();
            Changed?.Invoke();
            return;
        }

        var analysis = await _service.AnalyseAsync(selected.Identity, SelectedWindow);
        if (version != _version)
            return;
        _analysis = analysis;
        Populate(analysis);
        CoverageText = analysis.CoverageText;
        if (!keepStatus)
            ClearStatus();
        RebuildPreview();
        Changed?.Invoke();
    }

    private void Populate(RepairAnalysis analysis)
    {
        ClearEvidence();
        var evidence = analysis.Evidence;
        var review = analysis.Review;
        foreach (var limitation in evidence.Limitations)
            Limitations.Add(limitation);
        foreach (var block in evidence.Blocks)
            Blocks.Add(new RepairBlockRow(block, DescribeRuleStatus(evidence.Application, block, review)));

        var window = evidence.Window.Label.ToLowerInvariant();
        var name = evidence.Application.DisplayName;
        if (evidence.HistoryUnavailable is not null)
            EvidenceSummary = "Connection history could not be read, so no blocked records can be shown.";
        else if (evidence.Blocks.Count == 0)
            EvidenceSummary = $"No blocked records were saved for {name} in the {window}. That does not show that nothing was blocked: " +
                "history is opt-in and sampled, and it may not cover the whole window.";
        else
            EvidenceSummary = $"{evidence.Blocks.Count:N0} blocked destination{(evidence.Blocks.Count == 1 ? string.Empty : "s")} " +
                $"from {evidence.BlockedRecords:N0} sampled record{(evidence.BlockedRecords == 1 ? string.Empty : "s")} for {name} in the {window}.";
        if (evidence.OtherRecords > 0)
            EvidenceSummary += $" {evidence.OtherRecords:N0} other sampled record{(evidence.OtherRecords == 1 ? string.Empty : "s")} " +
                "for this application (for example established connections) were also saved in this window; they are not blocks.";

        if (review is null)
        {
            ExceptionsSummary = analysis.ExceptionsUnavailable ?? "Exceptions could not be read.";
            ExceptionNotices.Add("No rule is previewed while the exceptions cannot be read, because conflicts cannot be checked.");
            return;
        }

        foreach (var match in review.Matches)
            Matches.Add(new RepairMatchRow(match));
        ExceptionsSummary = review.Matches.Count == 0
            ? "No related exceptions were found for this executable path or for all applications."
            : $"{review.Matches.Count:N0} exception{(review.Matches.Count == 1 ? string.Empty : "s")} may relate to this application.";
        if (review.RuleBlockedReason is { } blocked)
            ExceptionNotices.Add(blocked);
        if (review.PermanentUnavailableReason is { } permanent)
            ExceptionNotices.Add(permanent);
        foreach (var warning in review.Warnings)
            ExceptionNotices.Add(warning);
    }

    private static string DescribeRuleStatus(RepairApplication application, RepairObservedBlock block, RepairExceptionReview? review)
    {
        if (!RepairRuleScope.TryCreate(application, block, out _, out var refusal))
            return $"No rule: {refusal.Summary.ToLowerInvariant()}";
        if (review is null)
            return "No rule: exceptions unavailable";
        return review.CanPreviewRule ? "Rule can be previewed" : "No rule: an exception conflicts";
    }

    private void RebuildPreview()
    {
        _proposal = null;
        if (_selectedBlock is null || _analysis is null)
        {
            PreviewText = NoSelectionPreview;
            return;
        }

        if (_analysis.Review is not { } review)
        {
            PreviewText = "No rule is previewed because the exceptions could not be read, so conflicts cannot be checked. " +
                (_analysis.ExceptionsUnavailable ?? string.Empty);
            return;
        }

        if (!RepairRuleScope.TryCreate(_analysis.Evidence.Application, _selectedBlock.Block, out var scope, out var refusal))
        {
            PreviewText = $"No rule can be previewed for this destination. {refusal.Reason}";
            return;
        }

        var result = RepairProposalBuilder.Create(scope, review, SelectedDuration);
        if (result.IsAllowed)
        {
            _proposal = result.Proposal;
            PreviewText = result.Proposal.Preview;
        }
        else
            PreviewText = $"No rule is previewed for these choices. {result.Refusal}";
    }

    private void ClearEvidence()
    {
        Blocks.Clear();
        Matches.Clear();
        Limitations.Clear();
        ExceptionNotices.Clear();
        ExceptionsSummary = string.Empty;
    }

    private void SetStatus(RepairStatusSeverity severity, string message)
    {
        StatusSeverity = severity;
        StatusMessage = message;
    }

    private void ClearStatus()
    {
        StatusMessage = string.Empty;
        StatusSeverity = RepairStatusSeverity.Informational;
    }

    private void BeginBusy()
    {
        _busy++;
        Changed?.Invoke();
    }

    private void EndBusy()
    {
        _busy--;
        Changed?.Invoke();
    }
}

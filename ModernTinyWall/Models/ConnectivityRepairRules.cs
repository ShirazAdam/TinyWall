using ModernTinyWall.Exceptions;
using ModernTinyWall.Services;
using ModernTinyWall.TinyWall;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ModernTinyWall.Models;

/// <param name="Summary">A short label for tables.</param>
/// <param name="Reason">The full explanation shown beside the preview.</param>
internal sealed record RepairScopeRefusal(string Summary, string Reason);

/// <summary>
/// The narrowest rule this workflow will preview: one executable, one remote address, one protocol, one port, outbound only.
/// </summary>
internal sealed record RepairRuleScope(string ExecutablePath, Protocol Protocol, IPAddress RemoteAddress, int RemotePort)
{
    internal static bool TryCreate(
        RepairApplication application, RepairObservedBlock block,
        [NotNullWhen(true)] out RepairRuleScope? scope, [NotNullWhen(false)] out RepairScopeRefusal? refusal)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(block);
        scope = null;
        if (application.ExecutablePath is not { } path)
        {
            refusal = new("No executable path", application.Kind switch
            {
                RepairIdentityKind.PackageIdentity => "The history identifies this application by package, not by an executable path.",
                RepairIdentityKind.System => "The history attributes this activity to System, which does not identify an application.",
                _ => "The history recorded only a process name, which does not identify the executable."
            });
            return false;
        }

        var direction = block.Direction.Trim();
        if (!direction.Equals("Out", StringComparison.OrdinalIgnoreCase))
        {
            refusal = direction.Equals("In", StringComparison.OrdinalIgnoreCase)
                ? new("Not outbound",
                    "This block was inbound. This workflow only previews outbound rules; use Exceptions for inbound access.")
                : new("Direction unclear",
                    "The history does not show a single direction for this block, so an outbound rule cannot be justified from it.");
            return false;
        }

        var protocol = block.Protocol.Trim().ToUpperInvariant() switch
        {
            "TCP" => Protocol.TCP,
            "UDP" => Protocol.UDP,
            _ => (Protocol?)null
        };
        if (protocol is null)
        {
            refusal = new("Protocol not supported",
                $"Only TCP and UDP rules can be previewed; the history recorded protocol '{block.Protocol.Trim()}'.");
            return false;
        }

        var addressText = block.RemoteAddress.Trim();
        if (!IPAddress.TryParse(addressText, out var address) || !IsCompleteLiteral(addressText, address)
            || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
        {
            refusal = new("Destination incomplete",
                "The history did not record a usable remote address, so the destination cannot be named.");
            return false;
        }

        if (!int.TryParse(block.RemotePort.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            || port is < 1 or > 65535)
        {
            refusal = new("Destination incomplete",
                "The history did not record a remote port. A rule without a port would be wider than what was observed.");
            return false;
        }

        scope = new RepairRuleScope(path, protocol.Value, address, port);
        refusal = null;
        return true;
    }

    private static bool IsCompleteLiteral(string text, IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetwork ? text.Count(character => character == '.') == 3 : text.Contains(':');
}

internal sealed record RepairDuration(string Label, AppExceptionTimer Timer)
{
    internal bool IsPermanent => Timer == AppExceptionTimer.Permanent;

    internal static IReadOnlyList<RepairDuration> Options { get; } = Array.AsReadOnly(new RepairDuration[]
    {
        new("5 minutes", AppExceptionTimer.FOR_5_MINUTES),
        new("30 minutes", AppExceptionTimer.FOR_30_MINUTES),
        new("1 hour", AppExceptionTimer.FOR_1_HOUR),
        new("4 hours", AppExceptionTimer.FOR_4_HOURS),
        new("9 hours", AppExceptionTimer.FOR_9_HOURS),
        new("19 hours", AppExceptionTimer.FOR_24_HOURS),
        new("Until restart", AppExceptionTimer.UNTIL_REBOOT),
        new("Permanent", AppExceptionTimer.Permanent)
    });

    internal static RepairDuration Default => Options[0];
}

internal enum RepairMatchKind
{
    Executable,
    Service,
    AllApplications
}

internal sealed record RepairExceptionMatch(ExceptionRow Row, RepairMatchKind Kind, string Note);

/// <summary>
/// The exceptions that may relate to an executable, and what they mean for a new rule. Only the exact executable path, services
/// in that executable and global exceptions are considered; rule contents and effective precedence are not known.
/// </summary>
internal sealed record RepairExceptionReview(
    IReadOnlyList<RepairExceptionMatch> Matches,
    string? RuleBlockedReason,
    string? PermanentUnavailableReason,
    IReadOnlyList<string> Warnings,
    string Fingerprint)
{
    internal bool CanPreviewRule => RuleBlockedReason is null;
}

internal static class RepairExceptionReviewer
{
    internal const string CoverageNote =
        "Only exceptions for this exact executable path, services hosted in it and all-application exceptions are listed. " +
        "The contents of rule lists and port lists are not shown, and package rules, other Windows Firewall rules and the " +
        "effective WFP filters are not evaluated, so which rule decided a connection is not established.";

    internal const string HardBlockReason =
        "This executable has an application-wide hard block. A hard block takes precedence over allow rules, so no repair rule " +
        "is previewed. If the block is not intended, remove or change it in Exceptions.";

    internal const string GlobalHardBlockReason =
        "A hard block applies to all applications. It takes precedence over allow rules, so no repair rule is previewed. " +
        "Review it in Exceptions.";

    internal const string AlreadyUnrestrictedReason =
        "This executable already has an unrestricted allow exception, so a destination rule would add nothing. The observed block " +
        "is not explained by that exception; it may predate it or come from elsewhere.";

    internal const string WideningReason =
        "TinyWall merges a new permanent rule into an existing permanent exception for the same executable. Merging into the " +
        "local-network-only exception would make it unrestricted, so only temporary allowances are offered.";

    internal const string MergeReason =
        "TinyWall merges a new permanent rule into an existing permanent exception for the same executable, which would change " +
        "that exception, so only temporary allowances are offered. Edit the existing exception in Exceptions for a permanent change.";

    private enum PolicyKind { HardBlock, Unrestricted, UnrestrictedLocal, PortBased, RuleList, Other }

    private enum DurationKind { Permanent, UntilRestart, Temporary, Expired, Unknown }

    internal static RepairExceptionReview Review(string? executablePath, IReadOnlyList<ExceptionRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var matches = new List<RepairExceptionMatch>();
        var warnings = new List<string>();
        string? blocked = null;
        string? permanentUnavailable = null;

        foreach (var row in rows)
        {
            if (Classify(row, executablePath) is not { } kind)
                continue;
            var duration = ClassifyDuration(row.Duration);
            if (duration == DurationKind.Expired)
            {
                matches.Add(new(row, kind, "Expired; it no longer applies and is awaiting clean-up by the service."));
                continue;
            }

            var policy = ClassifyPolicy(row.Policy);
            var mergeable = duration is DurationKind.Permanent or DurationKind.Unknown;
            string note;
            switch (kind)
            {
                case RepairMatchKind.Executable:
                    switch (policy)
                    {
                        case PolicyKind.HardBlock:
                            blocked ??= HardBlockReason;
                            note = "Hard block: it takes precedence over allow rules for this executable.";
                            break;
                        case PolicyKind.Unrestricted:
                            blocked ??= AlreadyUnrestrictedReason;
                            note = "Already allows this executable inbound and outbound without port limits.";
                            break;
                        case PolicyKind.UnrestrictedLocal:
                            if (mergeable)
                                permanentUnavailable = WideningReason;
                            warnings.Add("An existing exception allows this executable on the local network only. A temporary " +
                                "allowance is separate from it and expires on its own.");
                            note = "Allows this executable on the local network only.";
                            break;
                        case PolicyKind.PortBased:
                            note = "Port-based allowance; the ports it covers are not shown here.";
                            break;
                        case PolicyKind.RuleList:
                            if (mergeable)
                                permanentUnavailable ??= MergeReason;
                            note = "Rule list; its individual rules are not shown here.";
                            break;
                        default:
                            if (mergeable)
                                permanentUnavailable ??= MergeReason;
                            note = "Policy not recognised by this review.";
                            break;
                    }
                    break;
                case RepairMatchKind.Service:
                    note = "Possible match only: the history does not record which service made the connection.";
                    if (policy == PolicyKind.HardBlock)
                        warnings.Add("A hard block exists for a service in this executable. The history cannot show whether it " +
                            "relates to this connection; a new rule applies to the whole executable and may not override it.");
                    break;
                default:
                    note = "Applies to all applications; this review does not test it against the destination.";
                    if (policy == PolicyKind.HardBlock)
                    {
                        blocked ??= GlobalHardBlockReason;
                        note = "Hard block for all applications: it takes precedence over allow rules.";
                    }
                    break;
            }

            if (duration is DurationKind.Temporary or DurationKind.UntilRestart)
                note += " Temporary.";
            matches.Add(new(row, kind, note));
        }

        var ordered = matches.OrderBy(match => match.Kind).ThenBy(match => match.Row.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        return new RepairExceptionReview(ordered, blocked, permanentUnavailable, warnings.Distinct().ToArray(), Fingerprint(matches));
    }

    private static string Fingerprint(IEnumerable<RepairExceptionMatch> matches) =>
        string.Join('\n', matches.OrderBy(match => match.Row.Id).Select(match => string.Join('|',
            match.Row.Id.ToString("N"), match.Kind, match.Row.SubjectType, match.Row.ServiceName, match.Row.Policy,
            ClassifyDuration(match.Row.Duration), match.Row.Details)));

    private static RepairMatchKind? Classify(ExceptionRow row, string? executablePath)
    {
        if (string.Equals(row.SubjectType, "Global", StringComparison.OrdinalIgnoreCase))
            return RepairMatchKind.AllApplications;
        if (executablePath is null || !string.Equals(row.SubjectType, "Executable", StringComparison.OrdinalIgnoreCase))
            return null;
        var rowPath = ConnectionHistoryService.NormaliseExecutablePath(row.Details) ?? row.Details.Trim();
        if (!string.Equals(rowPath, executablePath, StringComparison.OrdinalIgnoreCase))
            return null;
        return string.IsNullOrEmpty(row.ServiceName) ? RepairMatchKind.Executable : RepairMatchKind.Service;
    }

    private static PolicyKind ClassifyPolicy(string policy)
    {
        var text = policy.Trim();
        if (text.Equals("Hard block", StringComparison.OrdinalIgnoreCase))
            return PolicyKind.HardBlock;
        if (text.Equals("Unrestricted", StringComparison.OrdinalIgnoreCase))
            return PolicyKind.Unrestricted;
        if (text.Equals("Unrestricted, local network only", StringComparison.OrdinalIgnoreCase))
            return PolicyKind.UnrestrictedLocal;
        if (text.Equals("TCP", StringComparison.OrdinalIgnoreCase) || text.Equals("UDP", StringComparison.OrdinalIgnoreCase)
            || text.Equals("TCP/UDP", StringComparison.OrdinalIgnoreCase))
            return PolicyKind.PortBased;
        return text.StartsWith("Rule list", StringComparison.OrdinalIgnoreCase) ? PolicyKind.RuleList : PolicyKind.Other;
    }

    // Row durations include a live countdown, so only the kind of duration is compared.
    private static DurationKind ClassifyDuration(string duration)
    {
        var text = duration.Trim();
        if (text.Equals("Permanent", StringComparison.OrdinalIgnoreCase))
            return DurationKind.Permanent;
        if (text.Equals("Until restart", StringComparison.OrdinalIgnoreCase))
            return DurationKind.UntilRestart;
        if (text.StartsWith("Expired", StringComparison.OrdinalIgnoreCase))
            return DurationKind.Expired;
        return text.StartsWith("Expires in", StringComparison.OrdinalIgnoreCase) ? DurationKind.Temporary : DurationKind.Unknown;
    }
}

internal sealed record RepairProposal(
    RepairRuleScope Scope,
    RepairDuration Duration,
    FirewallPromptDecision Decision,
    FirewallLogEntry Entry,
    string Preview,
    IReadOnlyList<string> Warnings);

internal sealed record RepairProposalResult(RepairProposal? Proposal, string? Refusal)
{
    [MemberNotNullWhen(true, nameof(Proposal))]
    [MemberNotNullWhen(false, nameof(Refusal))]
    internal bool IsAllowed => Proposal is not null;
}

internal static class RepairProposalBuilder
{
    internal static RepairProposalResult Create(RepairRuleScope scope, RepairExceptionReview review, RepairDuration duration)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(review);
        ArgumentNullException.ThrowIfNull(duration);
        if (review.RuleBlockedReason is { } blocked)
            return new(null, blocked);
        if (duration.IsPermanent && review.PermanentUnavailableReason is { } permanent)
            return new(null, permanent);
        if (!RepairDuration.Options.Any(option => option.Timer == duration.Timer))
            return new(null, "Choose one of the listed durations.");

        var decision = duration.IsPermanent ? FirewallPromptDecision.AllowDestinationAlways : FirewallPromptDecision.AllowOnce;
        var entry = new FirewallLogEntry
        {
            Timestamp = DateTime.Now,
            Event = EventLogEvent.BLOCKED,
            Direction = RuleDirection.Out,
            Protocol = scope.Protocol,
            RemoteIp = scope.RemoteAddress.ToString(),
            RemotePort = scope.RemotePort,
            AppPath = scope.ExecutablePath
        };
        return new(new RepairProposal(scope, duration, decision, entry, Describe(scope, duration, decision, entry, review), review.Warnings), null);
    }

    private static string Describe(
        RepairRuleScope scope, RepairDuration duration, FirewallPromptDecision decision, FirewallLogEntry entry,
        RepairExceptionReview review)
    {
        var text = new StringBuilder(FirewallPromptRulePreview.Describe(entry, decision, duration.Timer));
        text.Append("\n\nScope of this rule:");
        text.Append($"\n- Application: every process that runs {scope.ExecutablePath}");
        text.Append($"\n- Destination: only {scope.RemoteAddress}");
        text.Append($"\n- Protocol and port: only {scope.Protocol} port {scope.RemotePort}");
        text.Append("\n- Direction: outbound only; inbound traffic is not allowed by this rule");
        text.Append("\n- Not included: other destinations, ports, protocols and applications");
        text.Append(duration.Timer switch
        {
            AppExceptionTimer.Permanent => "\n- Duration: permanent; it stays until you remove it in Exceptions or undo this change",
            AppExceptionTimer.UNTIL_REBOOT => "\n- Duration: until restart; it is removed automatically",
            _ => $"\n- Duration: {duration.Label}; it is removed automatically when the time is up"
        });
        if (decision == FirewallPromptDecision.AllowDestinationAlways)
            text.Append("\n- Hard blocks: no active application-wide hard block was found for this executable, so none is expected to be removed");
        if (review.Warnings.Count > 0)
        {
            text.Append("\n\nCheck before saving:");
            foreach (var warning in review.Warnings)
                text.Append($"\n- {warning}");
        }

        text.Append("\n\nThe change is saved through the same guarded path as other rule changes and is recorded in Rule change history, " +
            "where it can be undone while the settings are unchanged. It is not known that this rule will fix your connection " +
            "problem; the observed block may be unrelated to it.");
        return text.ToString();
    }
}

internal static class RepairUndo
{
    /// <summary>
    /// Finds the single new, undoable history record that mentions the executable. Returns null when the record cannot be
    /// identified with confidence, in which case undo must be done from Rule change history.
    /// </summary>
    internal static RuleChangeRecord? FindAppliedChange(
        IReadOnlyCollection<Guid> knownBefore, IEnumerable<RuleChangeRecord> after, string executablePath)
    {
        ArgumentNullException.ThrowIfNull(knownBefore);
        ArgumentNullException.ThrowIfNull(after);
        var candidates = after
            .Where(record => !knownBefore.Contains(record.Id) && record.CanUndo
                && string.Equals(record.Status, "Applied", StringComparison.Ordinal)
                && record.Summary.Contains(executablePath, StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }
}

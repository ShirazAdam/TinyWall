using ModernTinyWall.Services;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace ModernTinyWall.Models;

internal sealed record RepairWindow(string Label, TimeSpan Length)
{
    internal static IReadOnlyList<RepairWindow> Options { get; } = Array.AsReadOnly(new RepairWindow[]
    {
        new("Last 15 minutes", TimeSpan.FromMinutes(15)),
        new("Last hour", TimeSpan.FromHours(1)),
        new("Last 24 hours", TimeSpan.FromHours(24)),
        new("Last 7 days", TimeSpan.FromDays(7))
    });

    internal static RepairWindow Default => Options[1];
}

internal enum RepairIdentityKind
{
    ExecutablePath,
    PackageIdentity,
    NameOnly,
    System
}

/// <summary>
/// How a history record identifies an application. Only a full executable path can be turned into a rule.
/// </summary>
internal sealed record RepairApplication(string Identity, RepairIdentityKind Kind, string? ExecutablePath)
{
    internal string DisplayName => ExecutablePath is { } path ? Path.GetFileName(path) : Identity;

    internal static RepairApplication Classify(string? identity)
    {
        var trimmed = identity?.Trim() ?? string.Empty;
        if (ConnectionHistoryService.NormaliseExecutablePath(trimmed) is { } path)
            return new(path, RepairIdentityKind.ExecutablePath, path);
        if (string.Equals(trimmed, "System", StringComparison.OrdinalIgnoreCase))
            return new(trimmed, RepairIdentityKind.System, null);
        if (trimmed.StartsWith("S-1-15-2-", StringComparison.OrdinalIgnoreCase))
            return new(trimmed, RepairIdentityKind.PackageIdentity, null);
        return new(trimmed, RepairIdentityKind.NameOnly, null);
    }
}

internal sealed record RepairApplicationChoice(RepairApplication Application, int BlockedRecords, DateTimeOffset LastBlocked);

/// <summary>
/// Sampled blocked records for one destination. The record count is not a count of connection attempts.
/// </summary>
internal sealed record RepairObservedBlock(
    string Protocol,
    string RemoteAddress,
    string RemotePort,
    string Direction,
    int SampledRecords,
    DateTimeOffset FirstSampled,
    DateTimeOffset LastSampled);

/// <summary>
/// What is known about how complete the history is. <see cref="TrackingEnabled"/> is null when the options could not be read.
/// </summary>
internal sealed record RepairHistoryContext(
    bool? TrackingEnabled,
    IReadOnlyCollection<string> ExcludedPaths,
    string CoverageText);

internal sealed record RepairEvidence(
    RepairApplication Application,
    RepairWindow Window,
    DateTimeOffset WindowStart,
    IReadOnlyList<RepairObservedBlock> Blocks,
    int OtherRecords,
    int RetainedRecords,
    DateTimeOffset? OldestRetained,
    IReadOnlyList<string> Limitations,
    string? HistoryUnavailable)
{
    internal int BlockedRecords => Blocks.Sum(block => block.SampledRecords);
}

internal static class RepairLimitations
{
    internal const string SampledHistory =
        "Records are samples, not a firewall event log. While tracking is active, about every 30 seconds Modern TinyWall reads the " +
        "TinyWall service's recent blocked-connection log (only the last five minutes, held in the service's memory and cleared when it " +
        "restarts) and saves what it finds. Times are sample times rather than the moment of the block, and short-lived or repeated " +
        "attempts can be missed or merged. Counts are sampled records, not attempts.";

    internal const string NoCausation =
        "A blocked record does not show which rule or filter blocked the connection, nor that the block caused the problem you are " +
        "investigating. Treat it as a lead to check, not as a diagnosis.";

    internal const string TrackingOff =
        "Connection history tracking is switched off in Options, so no new records are being saved. Anything shown was saved earlier.";

    internal const string TrackingUnknown =
        "The history settings could not be read, so it is not known whether tracking is switched on.";

    internal const string ApplicationExcluded =
        "This application is excluded from connection history in Options, so no records are saved for it.";

    internal const string ExclusionsConfigured =
        "Connection history exclusions are configured. While they are, records without a full executable path are not saved.";

    internal const string NoHistory =
        "No connection history is retained on this PC, so there is no evidence to review. Switch on connection history in Options " +
        "if you want to collect it.";

    internal const string PackageIdentity =
        "These records identify the application by its package, not by an executable path, so a path-based rule cannot be created from them.";

    internal const string NameOnly =
        "These records identify the application only by a process name, not by an executable path, so the executable cannot be " +
        "identified reliably and no rule can be created from them.";

    internal const string SystemIdentity =
        "These records are attributed to System, which does not identify a particular application, so no rule can be created from them.";
}

internal static class RepairEvidenceBuilder
{
    internal static IReadOnlyList<RepairApplicationChoice> ListApplications(
        IEnumerable<ConnectionHistoryEntry> entries, RepairWindow window, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(window);
        var start = now - window.Length;
        return entries
            .Where(entry => IsBlocked(entry) && entry.LastSeen >= start)
            .Select(entry => (Entry: entry, Application: RepairApplication.Classify(entry.Application)))
            .GroupBy(item => item.Application.Identity, StringComparer.OrdinalIgnoreCase)
            .Select(group => new RepairApplicationChoice(
                group.First().Application, group.Count(), group.Max(item => item.Entry.LastSeen)))
            .OrderByDescending(choice => choice.LastBlocked)
            .ThenBy(choice => choice.Application.Identity, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    internal static RepairEvidence Build(
        IReadOnlyCollection<ConnectionHistoryEntry> entries, string application, RepairWindow window,
        DateTimeOffset now, RepairHistoryContext context, string? historyUnavailable = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(context);
        var target = RepairApplication.Classify(application);
        var start = now - window.Length;
        var inWindow = entries
            .Where(entry => entry.LastSeen >= start && string.Equals(
                RepairApplication.Classify(entry.Application).Identity, target.Identity, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var blocked = inWindow.Where(IsBlocked).ToArray();
        var blocks = blocked
            .GroupBy(entry => string.Join('|', entry.Protocol.Trim().ToUpperInvariant(),
                entry.RemoteAddress.Trim().ToUpperInvariant(), entry.RemotePort.Trim(), entry.Direction.Trim().ToUpperInvariant()),
                StringComparer.Ordinal)
            .Select(group =>
            {
                var first = group.First();
                return new RepairObservedBlock(
                    first.Protocol.Trim(), first.RemoteAddress.Trim(), first.RemotePort.Trim(), first.Direction.Trim(),
                    group.Count(), group.Min(entry => entry.FirstSeen), group.Max(entry => entry.LastSeen));
            })
            .OrderByDescending(block => block.LastSampled)
            .ThenByDescending(block => block.SampledRecords)
            .ThenBy(block => block.RemoteAddress, StringComparer.Ordinal)
            .ToArray();
        DateTimeOffset? oldest = entries.Count == 0 ? null : entries.Min(entry => entry.FirstSeen);
        var limitations = DescribeLimitations(target, start, oldest, entries.Count, context, historyUnavailable);
        return new RepairEvidence(target, window, start, blocks, inWindow.Length - blocked.Length, entries.Count, oldest,
            limitations, historyUnavailable);
    }

    private static bool IsBlocked(ConnectionHistoryEntry entry) =>
        string.Equals(entry.State, "Blocked", StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<string> DescribeLimitations(
        RepairApplication target, DateTimeOffset windowStart, DateTimeOffset? oldest, int retained,
        RepairHistoryContext context, string? historyUnavailable)
    {
        var limitations = new List<string>();
        if (historyUnavailable is not null)
            limitations.Add($"Connection history could not be read ({historyUnavailable}), so no blocked records can be shown.");
        if (context.TrackingEnabled is null)
            limitations.Add(RepairLimitations.TrackingUnknown);
        else if (!context.TrackingEnabled.Value)
            limitations.Add(RepairLimitations.TrackingOff);
        if (target.ExecutablePath is { } path && context.ExcludedPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
            limitations.Add(RepairLimitations.ApplicationExcluded);
        else if (context.ExcludedPaths.Count > 0)
            limitations.Add(RepairLimitations.ExclusionsConfigured);
        if (historyUnavailable is null && retained == 0)
            limitations.Add(RepairLimitations.NoHistory);
        else if (oldest is { } earliest && earliest > windowStart)
            limitations.Add($"The oldest retained record is from {earliest.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)}, " +
                $"after the start of this window ({windowStart.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)}). " +
                "Anything earlier is not available, so the window may be only partly covered; history keeps a limited number of " +
                "records and removes the oldest first.");
        switch (target.Kind)
        {
            case RepairIdentityKind.PackageIdentity:
                limitations.Add(RepairLimitations.PackageIdentity);
                break;
            case RepairIdentityKind.NameOnly:
                limitations.Add(RepairLimitations.NameOnly);
                break;
            case RepairIdentityKind.System:
                limitations.Add(RepairLimitations.SystemIdentity);
                break;
        }
        limitations.Add(RepairLimitations.SampledHistory);
        limitations.Add(RepairLimitations.NoCausation);
        return limitations;
    }
}

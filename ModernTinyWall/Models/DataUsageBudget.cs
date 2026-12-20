using ModernTinyWall.Services;
using ModernTinyWall.TinyWall;
using ModernTinyWall.ViewModels;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace ModernTinyWall.Models;

internal enum DataUsageBudgetPeriod
{
    Today,
    Rolling30Days
}

internal enum DataUsageBudgetTraffic
{
    Internet,
    All
}

/// <summary>Persisted budget. Enumerations are stored as names so unknown values are dropped rather than breaking the options file.</summary>
internal sealed record DataUsageBudget
{
    public Guid Id { get; init; }
    public string? ApplicationPath { get; init; }
    public string? Period { get; init; }
    public string? Traffic { get; init; }
    public long ThresholdBytes { get; init; }
}

/// <summary>Records that a budget has already been reported for a period, so it is not repeated.</summary>
internal sealed record DataUsageBudgetAlert
{
    public Guid BudgetId { get; init; }
    public string PeriodKey { get; init; } = string.Empty;
    public DateTimeOffset? TrackingStarted { get; init; }
    public string Signature { get; init; } = string.Empty;
    public DateTimeOffset AlertedAt { get; init; }
}

internal sealed record ValidDataUsageBudget(
    Guid Id, string? ApplicationPath, DataUsageBudgetPeriod Period, DataUsageBudgetTraffic Traffic, long ThresholdBytes)
{
    public string Signature => string.Join("|", ApplicationPath?.ToUpperInvariant() ?? "*", Period, Traffic,
        ThresholdBytes.ToString(CultureInfo.InvariantCulture));

    public string Scope => ApplicationPath is null ? "All applications" : Path.GetFileName(ApplicationPath);

    public string TrafficText => Traffic == DataUsageBudgetTraffic.Internet ? "Internet traffic" : "Internet and local traffic";

    public string PeriodText => Period == DataUsageBudgetPeriod.Today
        ? "today (local calendar day)"
        : "in the rolling 30 days (today and the previous 29 local days)";

    public string Description =>
        $"{Scope}: {DataUsageRow.FormatBytes(ThresholdBytes)} of {TrafficText} {PeriodText}";

    public DataUsageBudget ToStored() => new()
    {
        Id = Id,
        ApplicationPath = ApplicationPath,
        Period = Period.ToString(),
        Traffic = Traffic.ToString(),
        ThresholdBytes = ThresholdBytes
    };
}

internal sealed record DataUsageBudgetStatus(ValidDataUsageBudget Budget, long? UsedBytes, bool Reached, string Text);

internal sealed record DataUsageBudgetEvaluation(
    IReadOnlyList<DataUsageBudgetStatus> Statuses,
    DataUsageBudgetAlert[] Alerts,
    IReadOnlyList<DataUsageBudgetStatus> NewlyReached,
    bool AlertsChanged);

internal sealed record DataUsageBudgetNotification(string Title, string Message);

internal static class DataUsageBudgets
{
    internal const int MaximumBudgets = 20;
    internal const long MaximumThresholdBytes = 1L << 50;
    internal const string RollingPeriodKey = "rolling-30-days";
    internal const double RearmFraction = 0.9;

    /// <summary>Drops invalid, duplicate or excess budgets. Corrupt entries are ignored instead of failing the options file.</summary>
    internal static IReadOnlyList<ValidDataUsageBudget> Validate(IEnumerable<DataUsageBudget?>? budgets)
    {
        var valid = new List<ValidDataUsageBudget>();
        var ids = new HashSet<Guid>();
        var signatures = new HashSet<string>(StringComparer.Ordinal);
        foreach (var budget in budgets ?? Array.Empty<DataUsageBudget?>())
        {
            if (budget is null || budget.ThresholdBytes is <= 0 or > MaximumThresholdBytes ||
                !TryParse<DataUsageBudgetPeriod>(budget.Period, out var period) ||
                !TryParse<DataUsageBudgetTraffic>(budget.Traffic, out var traffic))
                continue;
            string? path = null;
            if (!string.IsNullOrWhiteSpace(budget.ApplicationPath) &&
                (path = ConnectionHistoryService.NormaliseExecutablePath(budget.ApplicationPath)) is null)
                continue;
            var candidate = new ValidDataUsageBudget(Guid.Empty, path, period, traffic, budget.ThresholdBytes);
            if (!signatures.Add(candidate.Signature))
                continue;
            // Entries without a usable identity get one derived from their settings so alert state stays stable.
            var id = budget.Id != Guid.Empty && !ids.Contains(budget.Id) ? budget.Id : DeriveId(candidate.Signature);
            if (!ids.Add(id))
                continue;
            valid.Add(candidate with { Id = id });
            if (valid.Count == MaximumBudgets)
                break;
        }
        return valid;
    }

    internal static DataUsageBudgetEvaluation Evaluate(
        IReadOnlyList<ValidDataUsageBudget> budgets,
        IEnumerable<DataUsageBudgetAlert?>? alerts,
        DataUsageSnapshot? today,
        DataUsageSnapshot? rolling,
        DateOnly localToday,
        DateTimeOffset now)
    {
        var previous = (alerts ?? Array.Empty<DataUsageBudgetAlert?>()).OfType<DataUsageBudgetAlert>()
            .GroupBy(alert => alert.BudgetId).ToDictionary(group => group.Key, group => group.Last());
        var statuses = new List<DataUsageBudgetStatus>();
        var newlyReached = new List<DataUsageBudgetStatus>();
        var next = new List<DataUsageBudgetAlert>();
        foreach (var budget in budgets)
        {
            previous.TryGetValue(budget.Id, out var existing);
            var snapshot = budget.Period == DataUsageBudgetPeriod.Today ? today : rolling;
            if (snapshot is null || snapshot.Error is not null)
            {
                statuses.Add(new(budget, null, false,
                    $"{budget.Description}. Usage unavailable{(snapshot?.Error is { } error ? $": {error}" : ".")}"));
                if (existing?.Signature == budget.Signature)
                    next.Add(existing);
                continue;
            }

            var used = GetUsage(budget, snapshot);
            var periodKey = budget.Period == DataUsageBudgetPeriod.Today
                ? localToday.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : RollingPeriodKey;
            var alreadyAlerted = existing is not null && existing.PeriodKey == periodKey &&
                existing.TrackingStarted == snapshot.TrackingStarted && existing.Signature == budget.Signature;
            var reached = used >= budget.ThresholdBytes;
            var status = new DataUsageBudgetStatus(budget, used, reached,
                DescribeUsage(budget, used, reached, snapshot, localToday, now));
            statuses.Add(status);
            if (reached)
            {
                if (alreadyAlerted)
                {
                    next.Add(existing!);
                }
                else
                {
                    next.Add(new()
                    {
                        BudgetId = budget.Id,
                        PeriodKey = periodKey,
                        TrackingStarted = snapshot.TrackingStarted,
                        Signature = budget.Signature,
                        AlertedAt = now
                    });
                    newlyReached.Add(status);
                }
            }
            // Hysteresis stops a rolling total hovering around the threshold from alerting repeatedly.
            else if (alreadyAlerted && used >= budget.ThresholdBytes * RearmFraction)
            {
                next.Add(existing!);
            }
        }

        var alertsChanged = next.Count != previous.Count || next.Any(alert =>
            !previous.TryGetValue(alert.BudgetId, out var old) || old != alert);
        return new(statuses, [.. next], newlyReached, alertsChanged);
    }

    internal static DataUsageBudgetNotification Compose(IReadOnlyList<DataUsageBudgetStatus> reached)
    {
        ArgumentOutOfRangeException.ThrowIfZero(reached.Count);
        const string caveat = "Alert only: nothing was blocked or throttled. Recorded TCP/UDP totals are estimates.";
        var first = reached[0];
        var summary = $"{Shorten(first.Budget.Scope)} used {DataUsageRow.FormatBytes(first.UsedBytes ?? 0)} of " +
            $"{DataUsageRow.FormatBytes(first.Budget.ThresholdBytes)} " +
            (first.Budget.Period == DataUsageBudgetPeriod.Today ? "today" : "in 30 days");
        var message = reached.Count == 1
            ? $"{summary}. {caveat}"
            : $"{reached.Count:N0} budgets reached, including {summary}. {caveat}";
        return new("Data usage budget reached", message);
    }

    internal static string? TryCreate(string? applicationPath, int periodIndex, int trafficIndex, double amount, int unitIndex,
        IReadOnlyList<ValidDataUsageBudget> existing, out DataUsageBudget? budget)
    {
        budget = null;
        if (existing.Count >= MaximumBudgets)
            return $"No more than {MaximumBudgets} budgets can be configured.";
        string? path = null;
        if (applicationPath is not null && (path = ConnectionHistoryService.NormaliseExecutablePath(applicationPath)) is null)
            return "Enter a full executable path, such as C:\\Apps\\Example.exe.";
        var multiplier = unitIndex == 0 ? 1024d * 1024 : 1024d * 1024 * 1024;
        if (double.IsNaN(amount) || amount <= 0 || amount * multiplier > MaximumThresholdBytes)
            return "Enter a limit greater than zero and no more than 1,048,576 GiB.";
        var candidate = new DataUsageBudget
        {
            Id = Guid.NewGuid(),
            ApplicationPath = path,
            Period = (periodIndex == 1 ? DataUsageBudgetPeriod.Rolling30Days : DataUsageBudgetPeriod.Today).ToString(),
            Traffic = (trafficIndex == 1 ? DataUsageBudgetTraffic.All : DataUsageBudgetTraffic.Internet).ToString(),
            ThresholdBytes = Math.Max(1, (long)Math.Round(amount * multiplier))
        };
        var signature = Validate(new[] { candidate }).Single().Signature;
        if (existing.Any(budget => budget.Signature == signature))
            return "An identical budget already exists.";
        budget = candidate;
        return null;
    }

    private static long GetUsage(ValidDataUsageBudget budget, DataUsageSnapshot snapshot)
    {
        long total = 0;
        foreach (var application in snapshot.Applications)
        {
            if (budget.ApplicationPath is { } path && !string.Equals(path,
                    ConnectionHistoryService.NormaliseExecutablePath(application.ApplicationPath), StringComparison.OrdinalIgnoreCase))
                continue;
            var bytes = budget.Traffic == DataUsageBudgetTraffic.Internet
                ? checked(application.InternetReceived + application.InternetSent)
                : application.Total;
            total = checked(total + bytes);
        }
        return total;
    }

    private static string DescribeUsage(ValidDataUsageBudget budget, long used, bool reached,
        DataUsageSnapshot snapshot, DateOnly localToday, DateTimeOffset now)
    {
        var percentage = Math.Min(999, used * 100.0 / budget.ThresholdBytes);
        var text = $"{budget.Description}. Used {DataUsageRow.FormatBytes(used)} " +
            $"({percentage.ToString("N0", CultureInfo.CurrentCulture)}%){(reached ? "; reached" : string.Empty)}.";
        if (snapshot.TrackingStarted is not { } started)
            return text + " No recorded tracking start; totals may be incomplete.";
        var periodStart = budget.Period == DataUsageBudgetPeriod.Today ? localToday : localToday.AddDays(-29);
        if (DateOnly.FromDateTime(started.LocalDateTime) > periodStart ||
            (DateOnly.FromDateTime(started.LocalDateTime) == periodStart && started.LocalDateTime.TimeOfDay > TimeSpan.Zero))
            text += $" Tracking began {started.LocalDateTime.ToString("g", CultureInfo.CurrentCulture)}, so earlier usage in this period is not included.";
        if (!string.IsNullOrWhiteSpace(snapshot.Warning))
            text += $" {snapshot.Warning}";
        return text;
    }

    private static bool TryParse<T>(string? value, out T result) where T : struct, Enum =>
        Enum.TryParse(value, ignoreCase: true, out result) && Enum.IsDefined(result) &&
        !int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);

    private static Guid DeriveId(string signature) =>
        new(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("budget|" + signature)).AsSpan(0, 16));

    private static string Shorten(string value) => value.Length <= 40 ? value : value[..37] + "...";
}

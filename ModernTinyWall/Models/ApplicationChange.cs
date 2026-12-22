using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ModernTinyWall.Models;

internal enum ApplicationSignatureState
{
    Valid,
    Missing,
    NotTrusted
}

/// <summary>
/// The minimum retained to recognise a change: the file's SHA-256 hash and length, whether Windows trusted its embedded
/// signature, and, only when it did, the signer's name and certificate thumbprint. No file contents are kept.
/// </summary>
internal sealed record ExecutableIdentity(
    string Sha256,
    long Length,
    ApplicationSignatureState Signature,
    string? Publisher,
    string? SignerThumbprint)
{
    public bool SameAs(ExecutableIdentity other) =>
        string.Equals(Sha256, other.Sha256, StringComparison.OrdinalIgnoreCase) && Length == other.Length &&
        Signature == other.Signature && string.Equals(Publisher, other.Publisher, StringComparison.Ordinal);

    public string Describe() => Signature switch
    {
        ApplicationSignatureState.Valid => $"signed by {Publisher}, trusted by Windows",
        ApplicationSignatureState.Missing => "no embedded signature",
        _ => "embedded signature not trusted by Windows"
    };
}

internal sealed record ApplicationIdentityReading(ExecutableIdentity? Identity, string? Problem)
{
    public static ApplicationIdentityReading Failed(string problem) => new(null, problem);
}

internal enum ApplicationChangeKind
{
    RoutineUpdate,
    PublisherChanged,
    NowSigned,
    SignatureRemoved,
    SignatureNotTrusted,
    UnsignedChanged
}

/// <summary>
/// The retained identity for one executable path that has an application exception. <see cref="Baseline"/> is what later
/// observations are compared with; <see cref="Pending"/> holds a changed identity until the user marks it reviewed.
/// </summary>
internal sealed record ApplicationIdentityRecord(
    string Path,
    ExecutableIdentity Baseline,
    DateTimeOffset BaselineRecordedAt,
    DateTimeOffset LastCheckedAt,
    ExecutableIdentity? Pending,
    ApplicationChangeKind? Change,
    DateTimeOffset? ChangeDetectedAt,
    bool ChangeReviewed,
    string? LastProblem)
{
    public string FileName => System.IO.Path.GetFileName(Path) is { Length: > 0 } name ? name : Path;

    public bool NeedsReview => Change is not null && !ChangeReviewed;
}

internal enum ApplicationCheckOutcome
{
    BaselineRecorded,
    Unchanged,
    AlreadyReported,
    Changed,
    UnableToVerify
}

internal sealed record ApplicationCheckResult(ApplicationCheckOutcome Outcome, ApplicationIdentityRecord? Record, string? Problem)
{
    public bool ShouldNotify => Outcome == ApplicationCheckOutcome.Changed;
}

internal sealed record ApplicationChangeNotice(string Path, ApplicationChangeKind Kind, DateTimeOffset DetectedAt)
{
    public string FileName => System.IO.Path.GetFileName(Path) is { Length: > 0 } name ? name : Path;
}

/// <summary>
/// Compares a fresh reading with the retained identity. Nothing here can change a firewall rule. A reading that could not be
/// verified never produces a change: it is reported as unable to verify instead of risking a false alarm.
/// </summary>
internal static class ApplicationChangeEvaluator
{
    public static ApplicationCheckResult Evaluate(ApplicationIdentityRecord? record, string path, ApplicationIdentityReading reading, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(reading);
        if (reading.Identity is not { } current)
        {
            var problem = reading.Problem ?? "the file could not be verified.";
            return new(ApplicationCheckOutcome.UnableToVerify,
                record is null ? null : record with { LastCheckedAt = now, LastProblem = problem }, problem);
        }
        if (record is null)
            return new(ApplicationCheckOutcome.BaselineRecorded,
                new ApplicationIdentityRecord(path, current, now, now, null, null, null, false, null), null);

        var checkedRecord = record with { LastCheckedAt = now, LastProblem = null };
        if (current.SameAs(record.Baseline))
            return new(ApplicationCheckOutcome.Unchanged, record.Pending is null
                ? checkedRecord
                : checkedRecord with { Pending = null, Change = null, ChangeDetectedAt = null, ChangeReviewed = false }, null);
        if (record.Pending is { } pending && current.SameAs(pending))
            return new(ApplicationCheckOutcome.AlreadyReported, checkedRecord, null);

        var kind = Classify(record.Baseline, current);
        return new(ApplicationCheckOutcome.Changed, kind == ApplicationChangeKind.RoutineUpdate
            ? checkedRecord with { Baseline = current, BaselineRecordedAt = now, Pending = null, Change = kind, ChangeDetectedAt = now, ChangeReviewed = false }
            : checkedRecord with { Pending = current, Change = kind, ChangeDetectedAt = now, ChangeReviewed = false }, null);
    }

    public static ApplicationChangeKind Classify(ExecutableIdentity previous, ExecutableIdentity current) =>
        (previous.Signature, current.Signature) switch
        {
            (_, ApplicationSignatureState.NotTrusted) => ApplicationChangeKind.SignatureNotTrusted,
            (ApplicationSignatureState.Valid, ApplicationSignatureState.Valid) =>
                !string.IsNullOrWhiteSpace(previous.Publisher) && string.Equals(previous.Publisher, current.Publisher, StringComparison.Ordinal)
                    ? ApplicationChangeKind.RoutineUpdate
                    : ApplicationChangeKind.PublisherChanged,
            (_, ApplicationSignatureState.Valid) => ApplicationChangeKind.NowSigned,
            (ApplicationSignatureState.Valid, ApplicationSignatureState.Missing) => ApplicationChangeKind.SignatureRemoved,
            _ => ApplicationChangeKind.UnsignedChanged
        };

    /// <summary>Accepts the pending identity as the new baseline, only if it is still the one the user reviewed.</summary>
    public static ApplicationIdentityRecord? MarkReviewed(ApplicationIdentityRecord record, ExecutableIdentity? reviewedPending, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (record.Change is null)
            return null;
        if (record.Pending is { } pending)
            return reviewedPending is not null && pending.SameAs(reviewedPending)
                ? record with { Baseline = pending, BaselineRecordedAt = now, Pending = null, ChangeReviewed = true }
                : null;
        return reviewedPending is null ? record with { ChangeReviewed = true } : null;
    }

    public const string NotAVerdict = "This is not a malware verdict, and the firewall rule has not been changed.";

    public static string Describe(ApplicationIdentityRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var previous = record.Baseline;
        var detail = record.Change switch
        {
            null => record.LastProblem is { } problem
                ? $"Unable to verify at the last check: {problem} Nothing is reported as changed."
                : $"No change since {record.BaselineRecordedAt.LocalDateTime:g} ({previous.Describe()}).",
            ApplicationChangeKind.RoutineUpdate => $"Updated: the file changed and is still signed by the same publisher, {previous.Publisher}, and trusted by Windows. This looks like a routine update; review it if you did not expect one.",
            ApplicationChangeKind.PublisherChanged => $"The file changed and is now signed by a different publisher: {Signer(record.Pending)} instead of {previous.Publisher ?? "an unknown signer"}. Check that this is expected.",
            ApplicationChangeKind.NowSigned => $"The file changed and is now signed by {Signer(record.Pending)}, trusted by Windows; before, it had {previous.Describe()}.",
            ApplicationChangeKind.SignatureRemoved => $"The file changed and no longer has an embedded signature; before, it was signed by {previous.Publisher}. Modern TinyWall cannot confirm who published the new file.",
            ApplicationChangeKind.SignatureNotTrusted => "Windows could not verify the file's embedded signature as trusted, so Modern TinyWall cannot confirm who published it.",
            _ => "The file's contents changed. It has no embedded signature, so there is no publisher to compare. Windows system files are often catalogue-signed rather than embedded-signed and change with Windows updates."
        };
        if (record.Change is not null)
        {
            detail += $" Detected {record.ChangeDetectedAt?.LocalDateTime:g}.";
            if (record.ChangeReviewed)
                detail += " Reviewed.";
            if (record.LastProblem is { } problem)
                detail += $" Unable to verify at the last check: {problem}";
        }
        return detail;
    }

    public static string ShortDescription(ApplicationChangeKind kind) => kind switch
    {
        ApplicationChangeKind.RoutineUpdate => "updated, same signed publisher",
        ApplicationChangeKind.PublisherChanged => "changed, different signed publisher",
        ApplicationChangeKind.NowSigned => "changed, now signed",
        ApplicationChangeKind.SignatureRemoved => "changed, signature no longer present",
        ApplicationChangeKind.SignatureNotTrusted => "signature not trusted",
        _ => "changed, unsigned"
    };

    private static string Signer(ExecutableIdentity? identity) => identity?.Publisher ?? "an unknown signer";
}

internal sealed record ApplicationChangeNotification(string Title, string Message, int Count);

internal sealed record UnverifiedApplication(string Path, string Problem, DateTimeOffset CheckedAt);

internal sealed record ApplicationChangeRow(string Title, string Details, ApplicationIdentityRecord? Record)
{
    public bool CanMarkReviewed => Record?.NeedsReview == true;

    public static IReadOnlyList<ApplicationChangeRow> Build(IEnumerable<ApplicationIdentityRecord> records, IEnumerable<UnverifiedApplication> unverified)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(unverified);
        var rows = records
            .OrderByDescending(record => record.NeedsReview)
            .ThenByDescending(record => record.ChangeDetectedAt)
            .ThenBy(record => record.FileName, StringComparer.CurrentCultureIgnoreCase)
            .Select(record =>
            {
                var state = record.NeedsReview
                    ? record.Change == ApplicationChangeKind.RoutineUpdate ? "Updated - review" : "Changed - review"
                    : record.Change is not null ? "Reviewed"
                    : record.LastProblem is not null ? "Unable to verify" : "No change";
                var details = $"{record.Path}\n{ApplicationChangeEvaluator.Describe(record)}\nKnown identity: {record.Baseline.Describe()}; SHA-256 {Abbreviate(record.Baseline.Sha256)}; recorded {record.BaselineRecordedAt.LocalDateTime:g}.";
                if (record.Pending is { } pending)
                    details += $"\nCurrent file: {pending.Describe()}; SHA-256 {Abbreviate(pending.Sha256)}.";
                details += $"\nLast checked {record.LastCheckedAt.LocalDateTime:g}.";
                return new ApplicationChangeRow($"{record.FileName} - {state}", details, record);
            })
            .ToList();
        rows.AddRange(unverified.Select(item => new ApplicationChangeRow($"{(System.IO.Path.GetFileName(item.Path) is { Length: > 0 } name ? name : item.Path)} - Unable to verify",
            $"{item.Path}\nNo identity has been kept for this application yet, and it could not be verified at {item.CheckedAt.LocalDateTime:g}: {item.Problem} Nothing is reported as changed.", null)));
        return rows;
    }

    private static string Abbreviate(string hash) => hash.Length <= 16 ? hash : hash[..16] + "...";
}

/// <summary>
/// Groups change notices into at most one tray notification every <see cref="MinimumInterval"/>. It respects the history
/// opt-in, its own opt-in, history exclusions and the activity notification snooze; notices raised while snoozed or
/// disabled are not announced later, but stay on the Application changes page.
/// </summary>
internal sealed class ApplicationChangeNotificationQueue
{
    internal static readonly TimeSpan MinimumInterval = TimeSpan.FromMinutes(5);
    private readonly object _lock = new();
    private readonly List<ApplicationChangeNotice> _pending = [];
    private HashSet<string> _excludedPaths = new(StringComparer.OrdinalIgnoreCase);
    private bool _enabled;
    private DateTimeOffset? _snoozedUntil;
    private DateTimeOffset? _lastShown;

    public void Configure(bool enabled, IEnumerable<string> excludedPaths, DateTimeOffset? snoozedUntil)
    {
        ArgumentNullException.ThrowIfNull(excludedPaths);
        lock (_lock)
        {
            _enabled = enabled;
            _excludedPaths = excludedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
            _snoozedUntil = snoozedUntil;
            if (!_enabled)
                _pending.Clear();
            _pending.RemoveAll(notice => _excludedPaths.Contains(notice.Path));
        }
    }

    public void Add(IEnumerable<ApplicationChangeNotice> notices, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(notices);
        lock (_lock)
        {
            if (!_enabled || IsSnoozed(now))
                return;
            foreach (var notice in notices)
            {
                if (_excludedPaths.Contains(notice.Path))
                    continue;
                _pending.RemoveAll(existing => string.Equals(existing.Path, notice.Path, StringComparison.OrdinalIgnoreCase));
                _pending.Add(notice);
            }
        }
    }

    public ApplicationChangeNotification? TryTakeNotification(DateTimeOffset now)
    {
        lock (_lock)
        {
            if (!_enabled || IsSnoozed(now))
            {
                _pending.Clear();
                return null;
            }
            if (_pending.Count == 0 || (_lastShown is { } last && now - last < MinimumInterval && now >= last))
                return null;
            var notification = Compose(_pending);
            _pending.Clear();
            _lastShown = now;
            return notification;
        }
    }

    internal static ApplicationChangeNotification Compose(IReadOnlyList<ApplicationChangeNotice> notices)
    {
        ArgumentOutOfRangeException.ThrowIfZero(notices.Count);
        const string suffix = "Select to review. Firewall rules have not been changed.";
        if (notices.Count == 1)
        {
            var notice = notices[0];
            var title = notice.Kind == ApplicationChangeKind.RoutineUpdate ? "Application with an exception updated" : "Application with an exception changed";
            return new(title, $"{Shorten(notice.FileName)}: {ApplicationChangeEvaluator.ShortDescription(notice.Kind)}. {suffix}", 1);
        }
        var names = notices.Take(2).Select(notice => Shorten(notice.FileName)).ToArray();
        var remainder = notices.Count - names.Length;
        var list = remainder > 0 ? $"{string.Join(", ", names)} and {remainder:N0} more" : string.Join(" and ", names);
        return new("Applications with exceptions changed", $"{notices.Count:N0} applications changed: {list}. {suffix}", notices.Count);
    }

    private bool IsSnoozed(DateTimeOffset now) => _snoozedUntil is { } until && until > now;

    private static string Shorten(string value) => value.Length <= 40 ? value : value[..37] + "...";
}

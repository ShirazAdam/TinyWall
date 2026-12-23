using ModernTinyWall.Exceptions;
using ModernTinyWall.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ModernTinyWall.Services;

/// <summary>
/// When connection history observes network activity from an executable that has an application exception, compares the
/// file's current identity with the one retained for it and queues a review notification when it has changed. It is
/// opt-in, only runs while connection history is collected, and never changes a firewall rule.
/// </summary>
internal sealed class ApplicationChangeMonitor
{
    internal const int MaximumChecksPerSample = 8;
    internal const int MaximumUnverified = 50;
    internal static readonly TimeSpan RecheckInterval = TimeSpan.FromHours(1);
    internal static readonly TimeSpan RuleCacheLifetime = TimeSpan.FromMinutes(1);
    private readonly Func<CancellationToken, Task<IReadOnlyList<ExceptionRow>>> _readExceptions;
    private readonly ApplicationIdentityStore _store;
    private readonly Func<string, ApplicationIdentityReading> _read;
    private readonly Func<string, (long Length, DateTime LastWriteUtc)?> _stamp;
    private readonly Func<DateTimeOffset> _now;
    private readonly SemaphoreSlim _checking = new(1, 1);
    private readonly object _lock = new();
    private readonly Dictionary<string, ((long Length, DateTime LastWriteUtc)? Stamp, DateTimeOffset CheckedAt)> _recent = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, UnverifiedApplication> _unverified = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string>? _rulePaths;
    private DateTimeOffset _rulePathsReadAt;
    private HashSet<string> _excludedPaths = new(StringComparer.OrdinalIgnoreCase);
    private bool _enabled;
    private bool _reviewRequested;
    private string? _problem;

    public ApplicationChangeMonitor(ITinyWallExceptionStore exceptions)
        : this(cancellationToken => exceptions.GetExceptionsAsync(new ExceptionQuery(string.Empty), cancellationToken),
            new ApplicationIdentityStore(), ApplicationIdentityReader.Read, ReadStamp, () => DateTimeOffset.Now)
    {
    }

    internal ApplicationChangeMonitor(Func<CancellationToken, Task<IReadOnlyList<ExceptionRow>>> readExceptions, ApplicationIdentityStore store,
        Func<string, ApplicationIdentityReading> read, Func<string, (long Length, DateTime LastWriteUtc)?> stamp, Func<DateTimeOffset> now)
    {
        ArgumentNullException.ThrowIfNull(readExceptions);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(stamp);
        ArgumentNullException.ThrowIfNull(now);
        _readExceptions = readExceptions;
        _store = store;
        _read = read;
        _stamp = stamp;
        _now = now;
    }

    public ApplicationChangeNotificationQueue Notifications { get; } = new();

    public event Action? Changed;
    public event Action? NotificationReady;
    public event Action? ReviewRequested;

    public bool IsEnabled
    {
        get
        {
            lock (_lock)
                return _enabled;
        }
    }

    /// <summary>The last reason applications could not be checked at all, such as unreadable exceptions.</summary>
    public string? Problem
    {
        get
        {
            lock (_lock)
                return _problem;
        }
    }

    public void Configure(ModernTinyWallOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var exclusions = ConnectionHistoryService.NormaliseExclusions(options.ConnectionHistoryExcludedPaths);
        var enabled = options.CollectConnectionHistory && options.NotifyApplicationChanges;
        lock (_lock)
        {
            _enabled = enabled;
            _excludedPaths = exclusions.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!enabled)
            {
                _recent.Clear();
                _unverified.Clear();
                _problem = null;
            }
            foreach (var path in exclusions)
                _unverified.Remove(path);
        }
        Notifications.Configure(enabled, exclusions,
            FirstObservedNotificationQueue.NormaliseSnooze(options.FirstObservedNotificationsSnoozedUntil, _now()));
        Changed?.Invoke();
    }

    public async Task ObserveAsync(IReadOnlyCollection<string> observedPaths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(observedPaths);
        if (!IsEnabled || observedPaths.Count == 0 || !await _checking.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            return;
        var notices = new List<ApplicationChangeNotice>();
        try
        {
            var rulePaths = await GetRulePathsAsync(cancellationToken).ConfigureAwait(false);
            if (rulePaths is null)
                return;
            var now = _now();
            List<(string Path, ((long Length, DateTime LastWriteUtc)? Stamp, DateTimeOffset CheckedAt)? Recent)> eligible = [];
            lock (_lock)
            {
                if (!_enabled)
                    return;
                foreach (var path in observedPaths.Select(ConnectionHistoryService.NormaliseExecutablePath).OfType<string>()
                    .Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (rulePaths.Contains(path) && !_excludedPaths.Contains(path))
                        eligible.Add((path, _recent.TryGetValue(path, out var recent) ? recent : null));
                }
            }
            var candidates = eligible
                .Where(item => item.Recent is not { } recent || now < recent.CheckedAt || now - recent.CheckedAt >= RecheckInterval
                    || !Equals(recent.Stamp, _stamp(item.Path)))
                .OrderBy(item => item.Recent is not null)
                .ThenBy(item => item.Recent?.CheckedAt)
                .Take(MaximumChecksPerSample)
                .Select(item => item.Path)
                .ToArray();

            foreach (var path in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var stamp = _stamp(path);
                var reading = _read(path);
                var checkedAt = _now();
                var result = _store.Apply(path, reading, checkedAt);
                lock (_lock)
                {
                    _recent[path] = (stamp, checkedAt);
                    if (result.Outcome == ApplicationCheckOutcome.UnableToVerify && result.Record is null)
                    {
                        _unverified[path] = new(path, result.Problem ?? "the file could not be verified.", checkedAt);
                        while (_unverified.Count > MaximumUnverified)
                            _unverified.Remove(_unverified.Values.MinBy(item => item.CheckedAt)!.Path);
                    }
                    else
                    {
                        _unverified.Remove(path);
                    }
                    _problem = null;
                }
                if (result.ShouldNotify && result.Record?.Change is { } kind)
                    notices.Add(new(path, kind, checkedAt));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException or InvalidOperationException)
        {
            Debug.WriteLine($"Application identities could not be checked: {ex}");
            lock (_lock)
                _problem = $"Retained application identities could not be used ({ex.Message}). Nothing is reported as changed; clear them to start again.";
        }
        finally
        {
            _checking.Release();
        }

        if (notices.Count > 0)
        {
            Notifications.Add(notices, _now());
            NotificationReady?.Invoke();
        }
        Changed?.Invoke();
    }

    public IReadOnlyList<ApplicationIdentityRecord> GetRecords() => _store.Read();

    public IReadOnlyList<UnverifiedApplication> GetUnverified()
    {
        lock (_lock)
            return _unverified.Values.OrderByDescending(item => item.CheckedAt).ToArray();
    }

    public bool MarkReviewed(ApplicationIdentityRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var changed = _store.MarkReviewed(record.Path, record.Pending, _now());
        if (changed)
            Changed?.Invoke();
        return changed;
    }

    public async Task ClearAsync()
    {
        await _checking.WaitAsync().ConfigureAwait(false);
        try
        {
            _store.Clear();
            lock (_lock)
            {
                _recent.Clear();
                _unverified.Clear();
                _problem = null;
            }
        }
        finally
        {
            _checking.Release();
        }
        Changed?.Invoke();
    }

    public void RequestReview()
    {
        lock (_lock)
            _reviewRequested = true;
        ReviewRequested?.Invoke();
    }

    public bool TryConsumeReviewRequest()
    {
        lock (_lock)
        {
            var requested = _reviewRequested;
            _reviewRequested = false;
            return requested;
        }
    }

    /// <summary>Executable paths named by application exceptions, including service exceptions, after normalisation.</summary>
    internal static HashSet<string> GetEligiblePaths(IEnumerable<ExceptionRow> rows) =>
        rows.Where(row => string.Equals(row.SubjectType, "Executable", StringComparison.OrdinalIgnoreCase))
            .Select(row => ConnectionHistoryService.NormaliseExecutablePath(row.Details))
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private async Task<HashSet<string>?> GetRulePathsAsync(CancellationToken cancellationToken)
    {
        var now = _now();
        lock (_lock)
        {
            if (_rulePaths is { } cached && now - _rulePathsReadAt < RuleCacheLifetime && now >= _rulePathsReadAt)
                return cached;
        }
        IReadOnlyList<ExceptionRow> rows;
        try
        {
            rows = await _readExceptions(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Debug.WriteLine($"Exceptions could not be read for application change checks: {ex}");
            lock (_lock)
                _problem = $"Application exceptions could not be read ({ex.Message}), so applications were not checked.";
            return null;
        }

        var paths = GetEligiblePaths(rows);
        _store.Prune(paths);
        lock (_lock)
        {
            _rulePaths = paths;
            _rulePathsReadAt = now;
            _problem = null;
            foreach (var path in _unverified.Keys.Where(path => !paths.Contains(path)).ToArray())
                _unverified.Remove(path);
        }
        return paths;
    }

    private static (long Length, DateTime LastWriteUtc)? ReadStamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.Length, info.LastWriteTimeUtc) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}

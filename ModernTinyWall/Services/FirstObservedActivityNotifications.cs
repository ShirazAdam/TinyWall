using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ModernTinyWall.Services;

/// <summary>
/// An application whose executable path had no earlier record in the retained local activity history.
/// Held in memory only; the underlying observation is the history record itself.
/// </summary>
internal sealed record FirstObservedActivity(
    string ExecutablePath,
    DateTimeOffset ObservedAt,
    string Protocol,
    string RemoteEndpoint,
    string State,
    string Direction,
    bool CoverageGapPossible)
{
    public string FileName => Path.GetFileName(ExecutablePath) is { Length: > 0 } name ? name : ExecutablePath;
}

internal sealed record FirstObservedNotification(string Title, string Message, int Count);

internal sealed class FirstObservedNotificationQueue
{
    internal const int MaximumReviewItems = 100;
    internal const string NotificationTitle = "First observed network activity";
    internal static readonly TimeSpan MinimumInterval = TimeSpan.FromMinutes(5);
    internal static readonly TimeSpan MaximumSnooze = TimeSpan.FromDays(1);
    private readonly object _lock = new();
    private readonly List<FirstObservedActivity> _review = [];
    private readonly List<FirstObservedActivity> _pending = [];
    private HashSet<string> _excludedPaths = new(StringComparer.OrdinalIgnoreCase);
    private bool _historyEnabled;
    private bool _notificationsEnabled;
    private DateTimeOffset? _snoozedUntil;
    private DateTimeOffset? _lastShown;

    public event Action? Changed;

    public void Configure(ModernTinyWallOptions options, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(options);
        lock (_lock)
        {
            _historyEnabled = options.CollectConnectionHistory;
            _notificationsEnabled = _historyEnabled && options.NotifyFirstObservedActivity;
            _snoozedUntil = NormaliseSnooze(options.FirstObservedNotificationsSnoozedUntil, now);
            _excludedPaths = ConnectionHistoryService.NormaliseExclusions(options.ConnectionHistoryExcludedPaths)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!_historyEnabled)
                _review.Clear();
            _review.RemoveAll(IsExcluded);
            if (!_notificationsEnabled)
                _pending.Clear();
            _pending.RemoveAll(IsExcluded);
        }
        Changed?.Invoke();
    }

    /// <summary>Discards snooze values in the past or implausibly far ahead (for example, from a corrupted options file).</summary>
    internal static DateTimeOffset? NormaliseSnooze(DateTimeOffset? snoozedUntil, DateTimeOffset now) =>
        snoozedUntil is { } until && until > now ? (until - now > MaximumSnooze ? now + MaximumSnooze : until) : null;

    public DateTimeOffset? GetSnoozedUntil(DateTimeOffset now)
    {
        lock (_lock)
            return NormaliseSnooze(_snoozedUntil, now);
    }

    public void Add(IEnumerable<FirstObservedActivity> activities, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(activities);
        var changed = false;
        lock (_lock)
        {
            if (!_historyEnabled)
                return;
            foreach (var activity in activities)
            {
                if (IsExcluded(activity) || _review.Any(existing => SamePath(existing, activity)))
                    continue;
                _review.Insert(0, activity);
                changed = true;
                if (_notificationsEnabled && !IsSnoozed(now) && !_pending.Any(existing => SamePath(existing, activity)))
                    _pending.Add(activity);
            }
            if (_review.Count > MaximumReviewItems)
                _review.RemoveRange(MaximumReviewItems, _review.Count - MaximumReviewItems);
        }
        if (changed)
            Changed?.Invoke();
    }

    /// <summary>
    /// Returns one grouped notification for everything observed since the last one, at most once per
    /// <see cref="MinimumInterval"/>. Observations made while snoozed or disabled are never announced later.
    /// </summary>
    public FirstObservedNotification? TryTakeNotification(DateTimeOffset now)
    {
        lock (_lock)
        {
            if (!_notificationsEnabled || IsSnoozed(now))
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

    public IReadOnlyList<FirstObservedActivity> GetReviewItems()
    {
        lock (_lock)
            return _review.ToArray();
    }

    private bool _reviewRequested;

    public event Action? ReviewRequested;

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

    public void Clear()
    {
        lock (_lock)
        {
            _review.Clear();
            _pending.Clear();
        }
        Changed?.Invoke();
    }

    internal static FirstObservedNotification Compose(IReadOnlyList<FirstObservedActivity> activities)
    {
        ArgumentOutOfRangeException.ThrowIfZero(activities.Count);
        const string caveat = "It may have been active before tracking started or during a gap; this alone does not mean it is unsafe.";
        string message;
        if (activities.Count == 1)
        {
            message = $"{Shorten(activities[0].FileName)} was first observed in this PC's activity history. {caveat}";
        }
        else
        {
            var names = activities.Take(2).Select(activity => Shorten(activity.FileName)).ToArray();
            var remainder = activities.Count - names.Length;
            var list = remainder > 0 ? $"{string.Join(", ", names)} and {remainder:N0} more" : string.Join(" and ", names);
            message = $"{activities.Count:N0} applications were first observed in this PC's activity history: {list}. {caveat}";
        }
        return new(NotificationTitle, message, activities.Count);
    }

    private static string Shorten(string value) => value.Length <= 40 ? value : value[..37] + "...";

    private bool IsSnoozed(DateTimeOffset now) => _snoozedUntil is { } until && until > now;

    private bool IsExcluded(FirstObservedActivity activity) => _excludedPaths.Contains(activity.ExecutablePath);

    private static bool SamePath(FirstObservedActivity left, FirstObservedActivity right) =>
        string.Equals(left.ExecutablePath, right.ExecutablePath, StringComparison.OrdinalIgnoreCase);
}

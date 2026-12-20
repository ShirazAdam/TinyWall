using ModernTinyWall.Models;
using ModernTinyWall.TinyWall;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ModernTinyWall.Services;

/// <summary>
/// Compares the TinyWall service's recorded data usage with the user's budgets while Modern TinyWall runs.
/// Alert only: it never changes firewall state.
/// </summary>
internal sealed class DataUsageBudgetMonitor
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private readonly Func<DataUsagePeriod, Task<DataUsageSnapshot>> _readUsage;
    private readonly IOptionsService _optionsService;
    private readonly Func<string, string> _convertPath;
    private readonly Func<DateTimeOffset> _now;
    private readonly SemaphoreSlim _evaluationLock = new(1, 1);
    private readonly object _stateLock = new();
    private CancellationTokenSource? _cancellation;
    private DataUsageBudgetAlert[]? _alerts;
    private IReadOnlyList<DataUsageBudgetStatus> _statuses = [];
    private DateTimeOffset? _lastChecked;

    public DataUsageBudgetMonitor()
        : this(period => Task.Run(() => new Controller("TinyWallController").ReadDataUsage(period)), new OptionsService(),
            path => ModernTinyWall.Windows.PathMapper.Instance.ConvertPathIgnoreErrors(path, ModernTinyWall.Windows.PathFormat.Win32),
            () => DateTimeOffset.Now)
    {
    }

    internal DataUsageBudgetMonitor(Func<DataUsagePeriod, Task<DataUsageSnapshot>> readUsage, IOptionsService optionsService,
        Func<string, string> convertPath, Func<DateTimeOffset> now)
    {
        _readUsage = readUsage;
        _optionsService = optionsService;
        _convertPath = convertPath;
        _now = now;
    }

    public event Action<DataUsageBudgetNotification>? BudgetsReached;
    public event Action? StatusChanged;

    public IReadOnlyList<DataUsageBudgetStatus> Statuses
    {
        get
        {
            lock (_stateLock)
                return _statuses;
        }
    }

    public DateTimeOffset? LastChecked
    {
        get
        {
            lock (_stateLock)
                return _lastChecked;
        }
    }

    public void Start()
    {
        lock (_stateLock)
        {
            if (_cancellation is not null)
                return;
            _cancellation = new CancellationTokenSource();
            _ = RunAsync(_cancellation.Token);
        }
    }

    public void Stop()
    {
        lock (_stateLock)
        {
            _cancellation?.Cancel();
            _cancellation = null;
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await EvaluateAsync(cancellationToken).ConfigureAwait(false);
                await Task.Delay(Interval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Data usage budgets could not be checked: {ex}");
                try
                {
                    await Task.Delay(Interval, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    internal async Task EvaluateAsync(CancellationToken cancellationToken = default)
    {
        await _evaluationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var options = await _optionsService.LoadAsync().ConfigureAwait(false);
            var budgets = DataUsageBudgets.Validate(options.DataUsageBudgets);
            if (budgets.Count == 0)
            {
                SetStatuses([], null);
                return;
            }

            var dayBefore = DateOnly.FromDateTime(_now().LocalDateTime);
            var today = budgets.Any(budget => budget.Period == DataUsageBudgetPeriod.Today)
                ? await ReadAsync(DataUsagePeriod.Today).ConfigureAwait(false) : null;
            var rolling = budgets.Any(budget => budget.Period == DataUsageBudgetPeriod.Rolling30Days)
                ? await ReadAsync(DataUsagePeriod.Last30Days).ConfigureAwait(false) : null;
            var now = _now();
            var localToday = DateOnly.FromDateTime(now.LocalDateTime);
            cancellationToken.ThrowIfCancellationRequested();
            // The service chooses its own day at query time; skip a reading that straddles local midnight.
            if (localToday != dayBefore)
                return;

            DataUsageBudgetAlert[] previous;
            lock (_stateLock)
                previous = _alerts ?? (options.DataUsageBudgetAlerts ?? []).OfType<DataUsageBudgetAlert>().ToArray();
            var evaluation = DataUsageBudgets.Evaluate(budgets, previous, today, rolling, localToday, now);
            lock (_stateLock)
                _alerts = evaluation.Alerts;
            if (evaluation.AlertsChanged)
            {
                try
                {
                    await _optionsService.UpdateAsync(current =>
                    {
                        var currentBudgets = DataUsageBudgets.Validate(current.DataUsageBudgets);
                        return current with
                        {
                            DataUsageBudgetAlerts = evaluation.Alerts.Where(alert => currentBudgets.Any(budget =>
                                budget.Id == alert.BudgetId && budget.Signature == alert.Signature)).ToArray()
                        };
                    }).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // The in-memory state still prevents repeats until Modern TinyWall restarts.
                    Debug.WriteLine($"Could not save data usage budget alert state: {ex}");
                }
            }

            SetStatuses(evaluation.Statuses, now);
            if (evaluation.NewlyReached.Count > 0 && options.DataUsageBudgetNotificationsEnabled)
                BudgetsReached?.Invoke(DataUsageBudgets.Compose(evaluation.NewlyReached));
        }
        finally
        {
            _evaluationLock.Release();
        }
    }

    public void RequestEvaluation() => _ = Task.Run(async () =>
    {
        try
        {
            await EvaluateAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Data usage budgets could not be checked: {ex}");
        }
    });

    private async Task<DataUsageSnapshot> ReadAsync(DataUsagePeriod period)
    {
        try
        {
            var snapshot = await _readUsage(period).ConfigureAwait(false);
            return snapshot with
            {
                Applications = snapshot.Applications
                    .Select(application => application with { ApplicationPath = _convertPath(application.ApplicationPath) })
                    .ToArray()
            };
        }
        catch (Exception ex)
        {
            return new([], null, $"The TinyWall service's data usage could not be read: {ex.Message}", null);
        }
    }

    private void SetStatuses(IReadOnlyList<DataUsageBudgetStatus> statuses, DateTimeOffset? checkedAt)
    {
        lock (_stateLock)
        {
            _statuses = statuses;
            _lastChecked = checkedAt;
        }
        StatusChanged?.Invoke();
    }
}

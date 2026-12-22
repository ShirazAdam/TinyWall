using Microsoft.Data.Sqlite;
using ModernTinyWall.TinyWall;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ModernTinyWall.Services;

internal sealed class ConnectionHistoryService
{
    private const int MaximumEntries = 5000;
    private static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(30);
    private static readonly SemaphoreSlim FileLock = new(1, 1);
    private static readonly Lazy<bool> SqliteProvider = new(() =>
    {
        SQLitePCL.Batteries_V2.Init();
        return true;
    });
    private readonly IConnectionsService _connectionsService;
    private readonly string _historyPath;
    private readonly object _monitorLock = new();
    private CancellationTokenSource? _monitorCancellation;
    private bool _isEnabled;
    private bool _collectInTray;
    private bool _isWindowVisible;
    private bool _isInTray;
    private bool _stopped;
    private HashSet<string> _excludedPaths = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset? _lastSavedSample;
    private DateTimeOffset? _lastDetectedGap;
    private string? _coverageWarning;
    private bool _waitingForSample;
    private bool _schemaInitialized;
    private int _retentionDays = 30;

    public ConnectionHistoryService(IConnectionsService connectionsService)
        : this(connectionsService, Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ModernTinyWall", "connection-history.db"))
    {
    }

    internal ConnectionHistoryService(IConnectionsService connectionsService, string historyPath)
    {
        ArgumentNullException.ThrowIfNull(connectionsService);
        ArgumentException.ThrowIfNullOrWhiteSpace(historyPath);
        _connectionsService = connectionsService;
        _historyPath = historyPath;
    }

    public event Action? CoverageChanged;
    public event Action<IReadOnlyList<FirstObservedActivity>>? ActivityFirstObserved;
    /// <summary>Raised after each saved sample with the distinct normalised executable paths it observed.</summary>
    public event Action<IReadOnlyList<string>>? ActivityObserved;
    public event Action? HistoryCleared;

    public void Configure(ModernTinyWallOptions options)
    {
        var exclusions = NormaliseExclusions(options.ConnectionHistoryExcludedPaths)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        lock (_monitorLock)
        {
            if (_stopped)
                return;
            var wasSampling = ShouldSample;
            var exclusionsChanged = !_excludedPaths.SetEquals(exclusions);
            _excludedPaths = exclusions;
            _isEnabled = options.CollectConnectionHistory;
            _collectInTray = options.CollectConnectionHistoryInTray;
            Volatile.Write(ref _retentionDays, options.ConnectionHistoryRetentionDays switch
            {
                <= 7 => 7,
                <= 30 => 30,
                _ => 90
            });
            UpdateMonitorLocked(wasSampling, exclusionsChanged);
        }
        CoverageChanged?.Invoke();
    }

    public void SetWindowState(bool isVisible, bool isInTray = false)
    {
        lock (_monitorLock)
        {
            var wasSampling = ShouldSample;
            _isWindowVisible = isVisible;
            _isInTray = isInTray;
            UpdateMonitorLocked(wasSampling);
        }
        CoverageChanged?.Invoke();
    }

    public void Stop()
    {
        lock (_monitorLock)
        {
            var wasSampling = ShouldSample;
            _stopped = true;
            UpdateMonitorLocked(wasSampling);
        }
        CoverageChanged?.Invoke();
    }

    public string GetCoverageText()
    {
        lock (_monitorLock)
        {
            var state = !_isEnabled || _stopped ? "Tracking inactive"
                : !ShouldSample ? "Tracking paused while the window is not visible"
                : _waitingForSample ? "Tracking active; waiting for a sample"
                : _isInTray ? "Tracking active in the tray" : "Tracking active";
            if (_coverageWarning is not null)
                state += $". {_coverageWarning}";
            if (_lastSavedSample is { } saved)
                state += $". Last saved sample this session: {saved.ToLocalTime():g}";
            if (_lastDetectedGap is { } gap)
                state += $". Most recent detected gap this session: {gap.ToLocalTime():g}";
            return state + ".";
        }
    }

    internal static string? NormaliseExecutablePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var path = value.Trim().Replace('/', '\\');
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            path = @"\\" + path[8..];
        else if (path.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase))
            path = path[4..];
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
            return null;
        try
        {
            var fullPath = Path.GetFullPath(path);
            var fileName = Path.GetFileName(fullPath);
            return fullPath.Length > Path.GetPathRoot(fullPath)?.Length &&
                fileName.Length > 0 && fileName.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 ? fullPath : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    internal static string[] NormaliseExclusions(IEnumerable<string>? paths) => paths is null ? [] :
        paths.Select(NormaliseExecutablePath).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();

    public async Task<IReadOnlyList<ConnectionHistoryEntry>> GetEntriesAsync(string searchText = "")
    {
        await FileLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT connection_key, application, protocol, local_address, local_port,
                       remote_address, remote_port, state, direction, first_seen, last_seen
                FROM history
                ORDER BY last_seen DESC;
                """;
            await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
            var entries = new List<ConnectionHistoryEntry>();
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                var entry = new ConnectionHistoryEntry(
                    reader.GetString(0), reader.GetString(1), reader.GetString(2),
                    reader.GetString(3), reader.GetString(4), reader.GetString(5),
                    reader.GetString(6), reader.GetString(7), reader.GetString(8),
                    DateTimeOffset.Parse(reader.GetString(9), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    DateTimeOffset.Parse(reader.GetString(10), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
                if (string.IsNullOrWhiteSpace(searchText)
                    || entry.Application.Contains(searchText, StringComparison.CurrentCultureIgnoreCase)
                    || entry.RemoteAddress.Contains(searchText, StringComparison.CurrentCultureIgnoreCase)
                    || entry.LocalAddress.Contains(searchText, StringComparison.CurrentCultureIgnoreCase)
                    || entry.Protocol.Contains(searchText, StringComparison.CurrentCultureIgnoreCase)
                    || entry.State.Contains(searchText, StringComparison.CurrentCultureIgnoreCase))
                    entries.Add(entry);
            }

            return entries;
        }
        finally
        {
            FileLock.Release();
        }
    }

    public async Task ClearAsync()
    {
        await FileLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!File.Exists(_historyPath))
                return;
            await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
            await using var secureDelete = connection.CreateCommand();
            secureDelete.CommandText = "PRAGMA secure_delete=ON;";
            await secureDelete.ExecuteNonQueryAsync().ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM history; VACUUM;";
            await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        }
        finally
        {
            FileLock.Release();
        }
        HistoryCleared?.Invoke();
    }

    private bool ShouldSample => !_stopped && _isEnabled && (_isWindowVisible || (_isInTray && _collectInTray));

    private void UpdateMonitorLocked(bool wasSampling, bool exclusionsChanged = false)
    {
        if (!ShouldSample || exclusionsChanged)
            _monitorCancellation?.Cancel();

        if (wasSampling && !ShouldSample)
            _lastDetectedGap = DateTimeOffset.UtcNow;
        if (ShouldSample && (!wasSampling || exclusionsChanged))
        {
            _waitingForSample = true;
            _coverageWarning = null;
        }
        StartMonitorLocked();
    }

    private void StartMonitorLocked()
    {
        if (!ShouldSample || _monitorCancellation is not null)
            return;

        var source = new CancellationTokenSource();
        _monitorCancellation = source;
        _ = Task.Run(() => MonitorAsync(source));
    }

    private async Task MonitorAsync(CancellationTokenSource source)
    {
        var cancellationToken = source.Token;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    var snapshot = await _connectionsService.GetHistorySnapshotAsync(cancellationToken).ConfigureAwait(false);
                    var firstObserved = await RecordSnapshotAsync(snapshot.Rows, cancellationToken).ConfigureAwait(false);
                    bool gapPossible;
                    lock (_monitorLock)
                        gapPossible = _waitingForSample || _lastDetectedGap is not null;
                    ReportSample(cancellationToken, saved: true, snapshot.BlockedLogAvailable
                        ? null : "Partial coverage: the TinyWall service's blocked connection log was unavailable");
                    if (firstObserved.Count > 0 && !cancellationToken.IsCancellationRequested)
                        ActivityFirstObserved?.Invoke(gapPossible
                            ? firstObserved.Select(activity => activity with { CoverageGapPossible = true }).ToArray()
                            : firstObserved);
                    if (ActivityObserved is { } observed && !cancellationToken.IsCancellationRequested)
                        observed(snapshot.Rows.Select(row => NormaliseExecutablePath(row.ExecutablePath)).OfType<string>()
                            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Connection history could not be updated: {ex}");
                    ReportSample(cancellationToken, saved: false, "A connection history sample could not be saved");
                }

                await Task.Delay(SampleInterval, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            lock (_monitorLock)
            {
                source.Dispose();
                _monitorCancellation = null;
                StartMonitorLocked();
            }
        }
    }

    private void ReportSample(CancellationToken cancellationToken, bool saved, string? warning)
    {
        lock (_monitorLock)
        {
            if (cancellationToken.IsCancellationRequested)
                return;
            var now = DateTimeOffset.UtcNow;
            if (!_waitingForSample && _lastSavedSample is { } previous && now - previous > SampleInterval * 2)
                _lastDetectedGap = now;
            _waitingForSample = false;
            _coverageWarning = warning;
            if (saved)
                _lastSavedSample = now;
            if (warning is not null)
                _lastDetectedGap = now;
        }
        CoverageChanged?.Invoke();
    }

    /// <summary>
    /// Saves a sample and returns applications, identified by normalised executable path, that had no record in the
    /// retained history before this sample. An empty history establishes a baseline instead of reporting everything.
    /// Blocked observations and rows without a full executable path are never reported.
    /// </summary>
    internal async Task<IReadOnlyList<FirstObservedActivity>> RecordSnapshotAsync(IReadOnlyList<ConnectionRow> rows, CancellationToken cancellationToken = default)
    {
        await FileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            HashSet<string> excludedPaths;
            lock (_monitorLock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                excludedPaths = _excludedPaths;
            }
            await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
            using var transaction = connection.BeginTransaction();
            var knownPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var hadHistory = false;
            await using (var known = connection.CreateCommand())
            {
                known.Transaction = transaction;
                known.CommandText = "SELECT DISTINCT application FROM history;";
                await using var reader = await known.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    hadHistory = true;
                    if (NormaliseExecutablePath(reader.GetString(0)) is { } knownPath)
                        knownPaths.Add(knownPath);
                }
            }
            var firstObserved = new List<FirstObservedActivity>();
            await using var upsert = connection.CreateCommand();
            upsert.Transaction = transaction;
            upsert.CommandText = """
                INSERT INTO history (
                    connection_key, application, protocol, local_address, local_port,
                    remote_address, remote_port, state, direction, first_seen, last_seen)
                VALUES ($key, $application, $protocol, $localAddress, $localPort,
                    $remoteAddress, $remotePort, $state, $direction, $seen, $seen)
                ON CONFLICT(connection_key) DO UPDATE SET
                    last_seen = excluded.last_seen;
                """;
            var parameters = new[]
            {
                ("$key", (object?)null), ("$application", null), ("$protocol", null),
                ("$localAddress", null), ("$localPort", null), ("$remoteAddress", null),
                ("$remotePort", null), ("$state", null), ("$direction", null), ("$seen", null)
            };
            foreach (var (name, _) in parameters)
                upsert.Parameters.Add(name, SqliteType.Text);

            var seenTime = DateTimeOffset.UtcNow;
            var seenAt = seenTime.ToString("O", CultureInfo.InvariantCulture);
            foreach (var row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = NormaliseExecutablePath(row.ExecutablePath);
                if (excludedPaths.Count > 0 && (path is null || excludedPaths.Contains(path)))
                    continue;
                if (hadHistory && path is not null && knownPaths.Add(path) &&
                    !string.Equals(row.State, "Blocked", StringComparison.OrdinalIgnoreCase))
                    firstObserved.Add(new(path, seenTime, row.Protocol, $"{row.RemoteAddress}:{row.RemotePort.Trim()}",
                        row.State, row.Direction, CoverageGapPossible: false));
                var values = new object?[]
                {
                    ConnectionHistoryEntry.CreateKey(row), row.Application, row.Protocol,
                    row.LocalAddress, row.LocalPort, row.RemoteAddress, row.RemotePort,
                    row.State, row.Direction, seenAt
                };
                for (var index = 0; index < values.Length; index++)
                    upsert.Parameters[index].Value = values[index] ?? DBNull.Value;
                await upsert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using var prune = connection.CreateCommand();
            prune.Transaction = transaction;
            prune.CommandText = """
                DELETE FROM history WHERE last_seen < $cutoff;
                DELETE FROM history
                WHERE connection_key NOT IN (
                    SELECT connection_key FROM history ORDER BY last_seen DESC LIMIT $maximum);
                """;
            prune.Parameters.AddWithValue("$cutoff",
                DateTimeOffset.UtcNow.AddDays(-Volatile.Read(ref _retentionDays)).ToString("O", CultureInfo.InvariantCulture));
            prune.Parameters.AddWithValue("$maximum", MaximumEntries);
            await prune.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            lock (_monitorLock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                transaction.Commit();
            }
            return firstObserved;
        }
        finally
        {
            FileLock.Release();
        }
    }

    private async Task<SqliteConnection> OpenConnectionAsync()
    {
        _ = SqliteProvider.Value;
        var directory = Path.GetDirectoryName(_historyPath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _historyPath,
            Mode = SqliteOpenMode.ReadWriteCreate
        }.ToString());
        try
        {
            await connection.OpenAsync().ConfigureAwait(false);
            await using (var privacy = connection.CreateCommand())
            {
                privacy.CommandText = "PRAGMA secure_delete=ON;";
                await privacy.ExecuteNonQueryAsync().ConfigureAwait(false);
            }
            if (!_schemaInitialized)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE IF NOT EXISTS history (
                        connection_key TEXT PRIMARY KEY COLLATE NOCASE,
                        application TEXT NOT NULL,
                        protocol TEXT NOT NULL,
                        local_address TEXT NOT NULL,
                        local_port TEXT NOT NULL,
                        remote_address TEXT NOT NULL,
                        remote_port TEXT NOT NULL,
                        state TEXT NOT NULL,
                        direction TEXT NOT NULL,
                        first_seen TEXT NOT NULL,
                        last_seen TEXT NOT NULL);
                    CREATE INDEX IF NOT EXISTS ix_history_last_seen ON history(last_seen DESC);
                    """;
                await command.ExecuteNonQueryAsync().ConfigureAwait(false);
                _schemaInitialized = true;
            }
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}

internal sealed record ConnectionHistoryEntry(
    string Key,
    string Application,
    string Protocol,
    string LocalAddress,
    string LocalPort,
    string RemoteAddress,
    string RemotePort,
    string State,
    string Direction,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen)
{
    public string FirstSeenText => FirstSeen.ToLocalTime().ToString("g");
    public string LastSeenText => LastSeen.ToLocalTime().ToString("g");
    public string LocalEndpoint => $"{LocalAddress}:{LocalPort}";
    public string RemoteEndpoint => $"{RemoteAddress}:{RemotePort}";

    public static string CreateKey(ConnectionRow row) =>
        string.Join("|", row.Application, row.Protocol, row.LocalAddress, row.LocalPort,
            row.RemoteAddress, row.RemotePort, row.State, row.Direction);
}

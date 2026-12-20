using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModernTinyWall.Exceptions;
using ModernTinyWall.Models;
using ModernTinyWall.Services;
using ModernTinyWall.TinyWall;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using System.Threading;
using System.Threading.Tasks;

namespace ModernTinyWall.Exceptions.Tests;

[TestClass]
public sealed class PremiumExperienceTests
{
    [TestMethod]
    public void ExceptionHealthFlagsBroadDuplicateAndAgeingRulesAsAdvisory()
    {
        var oldDate = DateTime.Now.AddDays(-200).ToString("yyyy/MM/dd HH:mm");
        var row = new ExceptionRow(Guid.NewGuid(), "Example", "Global", "", "Unrestricted", oldDate);

        var finding = ExceptionHealthAnalyzer.GetFinding(row, duplicateSubject: true);

        StringAssert.Contains(finding, "Multiple rules");
        StringAssert.Contains(finding, "applies globally");
        StringAssert.Contains(finding, "broad network access");
        StringAssert.Contains(finding, "over six months old");
        StringAssert.Contains(ExceptionHealthAnalyzer.CreateSummary(1), "advisory");
    }

    [TestMethod]
    public void ExceptionHealthDoesNotTreatLocalOnlyPolicyAsBroad()
    {
        var row = new ExceptionRow(Guid.NewGuid(), "Example", "Executable", @"C:\Example.exe",
            "Unrestricted, local network only", DateTime.Now.ToString("yyyy/MM/dd HH:mm"));

        var finding = ExceptionHealthAnalyzer.GetFinding(row, duplicateSubject: false);

        Assert.AreEqual(string.Empty, finding);
    }

    [TestMethod]
    public void TemporaryExceptionDescriptorShowsRestartExpiry()
    {
        var exception = new FirewallExceptionV3(new ExecutableSubject(@"C:\Example.exe"), new UnrestrictedPolicy())
        {
            Timer = AppExceptionTimer.UNTIL_REBOOT
        };

        var row = ExceptionDescriptor.CreateRow(exception);

        Assert.AreEqual("Until restart", row.Duration);
    }

    [TestMethod]
    [DataRow("127.0.0.1", "Loopback")]
    [DataRow("::ffff:192.168.1.1", "Private")]
    [DataRow("172.31.0.1", "Private")]
    [DataRow("169.254.1.1", "Link-local")]
    [DataRow("100.64.1.1", "Shared")]
    [DataRow("fc00::1", "Unique-local")]
    [DataRow("ff02::1", "Multicast")]
    [DataRow("not an address", "unavailable")]
    [DataRow("8.8.8.8", "not verified")]
    public void EndpointContextDescribesAddressesWithoutExternalLookup(string address, string expected)
    {
        StringAssert.Contains(EndpointContext.Describe(address), expected);
    }

    [TestMethod]
    public void MissingExecutableHasUnavailableSignature()
    {
        StringAssert.Contains(ApplicationSignature.Describe(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())), "unavailable");
    }

    [TestMethod]
    public void TrayStatusKeepsShortWarningsAndBoundsLongMessages()
    {
        const string warning = "Prompt monitoring unavailable; blocked.";
        Assert.AreEqual(warning, TrayStatusText.Compact($"  {warning}  "));
        Assert.AreEqual("Action failed. See details.", TrayStatusText.Compact("Action failed.\nSee details."));

        var shortened = TrayStatusText.Compact("Could not monitor outbound connection prompts. Connections remain blocked.");
        Assert.IsLessThanOrEqualTo(48, shortened.Length);
        StringAssert.StartsWith(shortened, "Could not monitor");
        StringAssert.EndsWith(shortened, "...");
    }

    [TestMethod]
    public void TrayStatusDoesNotSplitUnicodeAtTheClippingBoundary()
    {
        var shortened = TrayStatusText.Compact(new string('x', 44) + "\U0001F512" + new string('y', 20));

        Assert.IsLessThanOrEqualTo(48, shortened.Length);
        Assert.IsFalse(char.IsHighSurrogate(shortened[^4]));
        StringAssert.EndsWith(shortened, "...");
    }

    [TestMethod]
    public void HistoryDigestAndTimelineGroupOnlyObservedRecords()
    {
        var now = DateTimeOffset.UtcNow;
        var entries = new[]
        {
            new ConnectionHistoryEntry("1", "App.exe", "TCP", "a", "1", "b", "2", "Blocked", "Out", now.AddHours(-2), now.AddHours(-1)),
            new ConnectionHistoryEntry("2", "app.exe", "UDP", "a", "1", "c", "3", "Blocked", "Out", now, now),
            new ConnectionHistoryEntry("3", "App.exe", "TCP", "a", "1", "d", "4", "Established", "Out", now, now),
            new ConnectionHistoryEntry("4", "Other.exe", "TCP", "a", "1", "e", "5", "Blocked", "Out", now, now)
        };
        var digest = ConnectionHistorySummary.BlockedByApplication(entries);
        var timeline = ConnectionHistorySummary.ForApplication(entries, "APP.EXE");

        Assert.HasCount(2, digest);
        Assert.AreEqual(2, digest[0].ObservedConnections);
        Assert.AreEqual(now, digest[0].LastSeen);
        Assert.HasCount(3, timeline);
        Assert.AreEqual(now, timeline[0].LastSeen);
    }

    [TestMethod]
    public async Task ConnectionHistoryCoalescesRepeatedObservationsAndSupportsSearch()
    {
        using var directory = new TemporaryDirectory();
        var row = CreateConnectionRow("Example.exe", "203.0.113.8");
        var service = new ConnectionHistoryService(new FakeConnectionsService(), directory.FilePath);

        await service.RecordSnapshotAsync([row]);
        var first = await service.GetEntriesAsync();
        await service.RecordSnapshotAsync([row]);
        var second = await service.GetEntriesAsync("203.0.113.8");

        Assert.HasCount(1, first);
        Assert.HasCount(1, second);
        Assert.AreEqual(first[0].FirstSeen, second[0].FirstSeen);
        Assert.IsTrue(second[0].LastSeen >= first[0].LastSeen);
        Assert.AreEqual("Example.exe", second[0].Application);
    }

    [TestMethod]
    public async Task ConnectionHistoryPrunesEntriesOutsideRetentionWindow()
    {
        using var directory = new TemporaryDirectory();
        Directory.CreateDirectory(Path.GetDirectoryName(directory.FilePath)!);
        var service = new ConnectionHistoryService(new FakeConnectionsService(), directory.FilePath);
        _ = await service.GetEntriesAsync();
        await using (var connection = new SqliteConnection($"Data Source={directory.FilePath}"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO history VALUES (
                    'old-entry', 'Old.exe', 'TCP', '192.168.1.2', '50000',
                    '203.0.113.9', '443', 'Established', 'Out',
                    $lastSeen, $lastSeen);
                """;
            command.Parameters.AddWithValue("$lastSeen", DateTimeOffset.UtcNow.AddDays(-10).ToString("O"));
            await command.ExecuteNonQueryAsync();
        }
        service.Configure(new ModernTinyWallOptions { ConnectionHistoryRetentionDays = 7 });

        await service.RecordSnapshotAsync([]);

        Assert.IsEmpty(await service.GetEntriesAsync());
    }

    [TestMethod]
    public async Task HistoryExclusionsMatchNormalisedPathsWithoutRewritingPastObservations()
    {
        using var directory = new TemporaryDirectory();
        var service = new ConnectionHistoryService(new FakeConnectionsService(), directory.FilePath);
        var excluded = CreateConnectionRow("Example.exe", "203.0.113.8");
        await service.RecordSnapshotAsync([excluded]);
        var original = (await service.GetEntriesAsync()).Single();
        service.Configure(new ModernTinyWallOptions { ConnectionHistoryExcludedPaths = [@"\\?\c:\Apps\..\EXAMPLE.exe"] });

        await service.RecordSnapshotAsync([
            excluded,
            excluded with { RemoteAddress = "203.0.113.9", State = "Blocked" },
            excluded with { ExecutablePath = "", RemoteAddress = "203.0.113.10" },
            excluded with { ExecutablePath = @"C:\Other\Example.exe", RemoteAddress = "203.0.113.11" }
        ]);

        var entries = await service.GetEntriesAsync();
        Assert.HasCount(2, entries);
        Assert.AreEqual(original, entries.Single(entry => entry.RemoteAddress == "203.0.113.8"));
        Assert.IsTrue(entries.Any(entry => entry.RemoteAddress == "203.0.113.11"));
    }

    [TestMethod]
    public async Task ConnectionHistoryCapsStoredRecordsAcrossSamples()
    {
        using var directory = new TemporaryDirectory();
        var service = new ConnectionHistoryService(new FakeConnectionsService(), directory.FilePath);
        var rows = Enumerable.Range(1, 5000)
            .Select(port => CreateConnectionRow("Example.exe", "203.0.113.8") with { LocalPort = port.ToString() })
            .ToArray();
        await service.RecordSnapshotAsync(rows);
        await service.RecordSnapshotAsync([CreateConnectionRow("New.exe", "203.0.113.9")]);

        var entries = await service.GetEntriesAsync();
        Assert.HasCount(5000, entries);
        Assert.AreEqual("New.exe", entries[0].Application);
    }

    [TestMethod]
    public async Task TraySamplingRequiresBothOptInsAndDoesNotRunWhenMinimisedToTaskbar()
    {
        using var directory = new TemporaryDirectory();
        var connections = new ControlledConnectionsService();
        var service = new ConnectionHistoryService(connections, directory.FilePath);
        try
        {
            service.SetWindowState(isVisible: false, isInTray: true);
            service.Configure(new ModernTinyWallOptions { CollectConnectionHistoryInTray = true });
            StringAssert.StartsWith(service.GetCoverageText(), "Tracking inactive");

            var foregroundOnly = new ModernTinyWallOptions { CollectConnectionHistory = true };
            service.Configure(foregroundOnly);
            StringAssert.StartsWith(service.GetCoverageText(), "Tracking paused");
            Assert.AreEqual(0, connections.Calls);

            service.SetWindowState(isVisible: true);
            var foreground = await connections.NextSampleAsync();
            service.SetWindowState(isVisible: false);
            Assert.IsTrue(foreground.Token.IsCancellationRequested);
            service.Configure(foregroundOnly with { CollectConnectionHistoryInTray = true });
            StringAssert.StartsWith(service.GetCoverageText(), "Tracking paused");
            service.SetWindowState(isVisible: false, isInTray: true);
            Assert.AreEqual(1, connections.Calls, "An old sample must finish before its replacement starts.");
            foreground.Result.SetResult(new([CreateConnectionRow("Cancelled.exe", "203.0.113.8")], true));

            var tray = await connections.NextSampleAsync();
            var partial = WatchCoverageAsync(service, "Partial coverage");
            tray.Result.SetResult(new([CreateConnectionRow("Tray.exe", "203.0.113.9")], false));
            await partial;
            StringAssert.StartsWith(service.GetCoverageText(), "Tracking active in the tray");
            StringAssert.Contains(service.GetCoverageText(), "Most recent detected gap");
            Assert.AreEqual("Tray.exe", (await service.GetEntriesAsync()).Single().Application);

            service.Stop();
            Assert.IsTrue(tray.Token.IsCancellationRequested);
            service.Configure(foregroundOnly with { CollectConnectionHistoryInTray = true });
            service.SetWindowState(isVisible: true);
            StringAssert.StartsWith(service.GetCoverageText(), "Tracking inactive");
            Assert.AreEqual(2, connections.Calls);
        }
        finally
        {
            service.Stop();
            connections.ReleasePendingSamples();
        }
    }

    [TestMethod]
    public async Task ValidEmptyBlockedLogIsNotReportedAsAnOutage()
    {
        using var directory = new TemporaryDirectory();
        var connections = new ControlledConnectionsService();
        var service = new ConnectionHistoryService(connections, directory.FilePath);
        try
        {
            service.Configure(new ModernTinyWallOptions { CollectConnectionHistory = true });
            service.SetWindowState(isVisible: true);
            var sample = await connections.NextSampleAsync();
            var saved = WatchCoverageAsync(service, "Last saved sample");
            sample.Result.SetResult(new([], true));
            await saved;
            Assert.DoesNotContain("Partial coverage", service.GetCoverageText());
            Assert.DoesNotContain("detected gap", service.GetCoverageText());
        }
        finally
        {
            service.Stop();
            connections.ReleasePendingSamples();
        }
    }

    private static async Task WatchCoverageAsync(ConnectionHistoryService service, string text)
    {
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check()
        {
            if (service.GetCoverageText().Contains(text, StringComparison.Ordinal))
                changed.TrySetResult();
        }

        service.CoverageChanged += Check;
        try
        {
            Check();
            await changed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            service.CoverageChanged -= Check;
        }
    }

    private static ConnectionRow CreateConnectionRow(string application, string remoteAddress) =>
        new(application, @"C:\Example.exe", "TCP", "50000", "192.168.1.2", "443",
            remoteAddress, "Established", "Out");

    private sealed class FakeConnectionsService : IConnectionsService
    {
        public Task<IReadOnlyList<ConnectionRow>> GetConnectionsAsync(ConnectionQuery query, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ConnectionRow>>([]);

        public Task<ConnectionHistorySnapshot> GetHistorySnapshotAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ConnectionHistorySnapshot([], true));
    }

    private sealed class ControlledConnectionsService : IConnectionsService
    {
        private readonly System.Threading.Channels.Channel<PendingSample> _samples =
            System.Threading.Channels.Channel.CreateUnbounded<PendingSample>();
        private readonly System.Collections.Concurrent.ConcurrentBag<PendingSample> _pending = [];

        public int Calls => _pending.Count;

        public Task<IReadOnlyList<ConnectionRow>> GetConnectionsAsync(ConnectionQuery query, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The collector must request coverage with its snapshot.");

        public Task<ConnectionHistorySnapshot> GetHistorySnapshotAsync(CancellationToken cancellationToken)
        {
            var sample = new PendingSample(cancellationToken, new(TaskCreationOptions.RunContinuationsAsynchronously));
            _pending.Add(sample);
            if (!_samples.Writer.TryWrite(sample))
                sample.Result.TrySetCanceled();
            return sample.Result.Task;
        }

        public async Task<PendingSample> NextSampleAsync() =>
            await _samples.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        public void ReleasePendingSamples()
        {
            _samples.Writer.TryComplete();
            foreach (var sample in _pending)
                sample.Result.TrySetCanceled();
        }
    }

    private sealed record PendingSample(CancellationToken Token, TaskCompletionSource<ConnectionHistorySnapshot> Result);

    private sealed class TemporaryDirectory : IDisposable
    {
        public string FilePath { get; } = Path.Combine(Path.GetTempPath(), "TinyWallHistory-" + Guid.NewGuid(), "history.db");

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            var directory = Path.GetDirectoryName(FilePath);
            if (directory is not null && Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }
}

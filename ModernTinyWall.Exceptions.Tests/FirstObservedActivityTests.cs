using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModernTinyWall.Services;
using ModernTinyWall.TinyWall;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ModernTinyWall.Exceptions.Tests;

[TestClass]
public sealed class FirstObservedActivityTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public async Task EmptyHistoryIsABaselineAndOnlyUnseenAllowedPathsAreReported()
    {
        var path = Path.Combine(Path.GetTempPath(), "TinyWallFirstObserved-" + Guid.NewGuid(), "history.db");
        try
        {
            var service = new ConnectionHistoryService(new EmptyConnectionsService(), path);
            Assert.IsEmpty(await service.RecordSnapshotAsync([Row(@"C:\Apps\Known.exe")]));

            var reported = await service.RecordSnapshotAsync([
                Row(@"\\?\C:\APPS\known.exe", "203.0.113.2"),
                Row(@"C:\Apps\New.exe", "203.0.113.3"),
                Row(@"C:\Apps\New.exe", "203.0.113.4"),
                Row(@"C:\Apps\Blocked.exe") with { State = "Blocked" },
                Row("") with { Application = "svchost (1234)" }
            ]);

            Assert.HasCount(1, reported);
            Assert.AreEqual(@"C:\Apps\New.exe", reported[0].ExecutablePath);
            Assert.AreEqual("203.0.113.3:443", reported[0].RemoteEndpoint);
            Assert.IsEmpty(await service.RecordSnapshotAsync([Row(@"C:\Apps\New.exe", "203.0.113.5")]));

            service.Configure(new ModernTinyWallOptions { ConnectionHistoryExcludedPaths = [@"C:\Apps\Private.exe"] });
            Assert.IsEmpty(await service.RecordSnapshotAsync([Row(@"C:\Apps\Private.exe")]));

            await service.ClearAsync();
            Assert.IsEmpty(await service.RecordSnapshotAsync([Row(@"C:\Apps\Later.exe")]), "A cleared history starts a new baseline.");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [TestMethod]
    public void NotificationsAreGroupedRateLimitedAndNeverReplayedAfterSnooze()
    {
        var queue = new FirstObservedNotificationQueue();
        var options = new ModernTinyWallOptions { CollectConnectionHistory = true, NotifyFirstObservedActivity = true };
        queue.Configure(options, Now);

        queue.Add([Activity("A.exe"), Activity("B.exe"), Activity("C.exe"), Activity("a.exe")], Now);
        var first = queue.TryTakeNotification(Now);
        Assert.IsNotNull(first);
        Assert.AreEqual(3, first.Count);
        StringAssert.Contains(first.Message, "A.exe, B.exe and 1 more");
        StringAssert.Contains(first.Message, "first observed in this PC's activity history");
        StringAssert.Contains(first.Message, "does not mean it is unsafe");

        queue.Add([Activity("D.exe")], Now.AddMinutes(1));
        Assert.IsNull(queue.TryTakeNotification(Now.AddMinutes(1)));
        queue.Add([Activity("E.exe")], Now.AddMinutes(2));
        var grouped = queue.TryTakeNotification(Now.AddMinutes(5));
        Assert.AreEqual(2, grouped?.Count);

        queue.Configure(options with { FirstObservedNotificationsSnoozedUntil = Now.AddHours(1).AddMinutes(5) }, Now.AddMinutes(5));
        queue.Add([Activity("F.exe")], Now.AddMinutes(30));
        Assert.IsNull(queue.TryTakeNotification(Now.AddMinutes(30)));
        Assert.IsNull(queue.TryTakeNotification(Now.AddHours(2)), "Snoozed observations must not be announced later.");
        Assert.HasCount(6, queue.GetReviewItems());
    }

    [TestMethod]
    public void DisabledHistoryExclusionsAndClearingRemoveSessionReviewItems()
    {
        var queue = new FirstObservedNotificationQueue();
        var options = new ModernTinyWallOptions { CollectConnectionHistory = true };
        queue.Configure(options, Now);
        queue.Add([Activity("A.exe"), Activity("B.exe")], Now);
        Assert.IsNull(queue.TryTakeNotification(Now), "Notifications are opt-in.");
        Assert.HasCount(2, queue.GetReviewItems());

        queue.Configure(options with { ConnectionHistoryExcludedPaths = [@"c:\apps\a.exe"] }, Now);
        Assert.AreEqual("B.exe", queue.GetReviewItems().Single().FileName);

        queue.Clear();
        Assert.IsEmpty(queue.GetReviewItems());
        queue.Add([Activity("C.exe")], Now);
        queue.Configure(options with { CollectConnectionHistory = false, NotifyFirstObservedActivity = true }, Now);
        Assert.IsEmpty(queue.GetReviewItems());
        queue.Add([Activity("D.exe")], Now);
        Assert.IsEmpty(queue.GetReviewItems());
        Assert.IsNull(queue.TryTakeNotification(Now));
    }

    [TestMethod]
    public void SnoozeIgnoresPastValuesAndCapsImplausibleOnes()
    {
        Assert.IsNull(FirstObservedNotificationQueue.NormaliseSnooze(Now.AddMinutes(-1), Now));
        Assert.AreEqual(Now.AddHours(8), FirstObservedNotificationQueue.NormaliseSnooze(Now.AddHours(8), Now));
        Assert.AreEqual(Now.AddDays(1), FirstObservedNotificationQueue.NormaliseSnooze(Now.AddYears(5), Now));
    }

    private static FirstObservedActivity Activity(string name) =>
        new(@"C:\Apps\" + name, Now, "TCP", "203.0.113.1:443", "Established", "Out", CoverageGapPossible: false);

    private static ConnectionRow Row(string path, string remoteAddress = "203.0.113.1") =>
        new(path, path, "TCP", "50000", "192.168.1.2", "  443", remoteAddress, "Established", "Out");

    private sealed class EmptyConnectionsService : IConnectionsService
    {
        public Task<IReadOnlyList<ConnectionRow>> GetConnectionsAsync(ConnectionQuery query, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ConnectionRow>>([]);

        public Task<ConnectionHistorySnapshot> GetHistorySnapshotAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ConnectionHistorySnapshot([], true));
    }
}

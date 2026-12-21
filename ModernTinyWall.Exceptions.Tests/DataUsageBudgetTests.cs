using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModernTinyWall.Models;
using ModernTinyWall.Services;
using ModernTinyWall.TinyWall;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace ModernTinyWall.Exceptions.Tests;

[TestClass]
public sealed class DataUsageBudgetTests
{
    private const long GiB = 1024L * 1024 * 1024;
    private static readonly DateOnly Today = new(2026, 12, 20);
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Started = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void ValidationDropsCorruptDuplicateAndUnknownEntriesWithStableIdentities()
    {
        var id = Guid.NewGuid();
        DataUsageBudget?[] stored =
        [
            Budget(id, null, "Today", "Internet", GiB),
            Budget(id, null, "Rolling30Days", "All", GiB),
            Budget(Guid.Empty, @"C:\Apps\Example.exe", "today", "internet", GiB),
            Budget(Guid.NewGuid(), null, "Today", "Internet", GiB),
            Budget(Guid.NewGuid(), null, "Weekly", "Internet", GiB),
            Budget(Guid.NewGuid(), null, "3", "Internet", GiB),
            Budget(Guid.NewGuid(), null, "Today", "Internet", 0),
            Budget(Guid.NewGuid(), null, "Today", "Internet", DataUsageBudgets.MaximumThresholdBytes + 1),
            Budget(Guid.NewGuid(), "Example.exe", "Today", "Internet", GiB),
            null
        ];

        var first = DataUsageBudgets.Validate(stored);
        var second = DataUsageBudgets.Validate(stored);

        Assert.HasCount(3, first);
        Assert.AreEqual(id, first[0].Id);
        Assert.AreNotEqual(id, first[1].Id);
        Assert.AreEqual(DataUsageBudgetPeriod.Rolling30Days, first[1].Period);
        Assert.AreEqual(@"C:\Apps\Example.exe", first[2].ApplicationPath);
        CollectionAssert.AreEqual(first.Select(budget => budget.Id).ToArray(), second.Select(budget => budget.Id).ToArray());
        Assert.HasCount(DataUsageBudgets.MaximumBudgets, DataUsageBudgets.Validate(Enumerable.Range(1, 30)
            .Select(index => Budget(Guid.NewGuid(), null, "Today", "Internet", index * GiB))));
    }

    [TestMethod]
    public void BudgetsAlertOncePerDayAndReArmAtLocalMidnightOrCounterReset()
    {
        var budgets = DataUsageBudgets.Validate([Budget(Guid.NewGuid(), null, "Today", "Internet", 2 * GiB)]);
        var below = DataUsageBudgets.Evaluate(budgets, [], Snapshot(GiB), null, Today, Now);
        Assert.IsEmpty(below.NewlyReached);
        Assert.IsFalse(below.AlertsChanged);

        var reached = DataUsageBudgets.Evaluate(budgets, below.Alerts, Snapshot(GiB, GiB + 1), null, Today, Now);
        Assert.HasCount(1, reached.NewlyReached);
        Assert.IsTrue(reached.AlertsChanged);
        StringAssert.Contains(reached.Statuses[0].Text, "today (local calendar day)");

        var repeated = DataUsageBudgets.Evaluate(budgets, reached.Alerts, Snapshot(3 * GiB), null, Today, Now.AddMinutes(1));
        Assert.IsEmpty(repeated.NewlyReached);
        Assert.IsFalse(repeated.AlertsChanged);

        Assert.HasCount(1, DataUsageBudgets.Evaluate(budgets, reached.Alerts, Snapshot(3 * GiB), null, Today.AddDays(1), Now.AddDays(1)).NewlyReached);
        Assert.HasCount(1, DataUsageBudgets.Evaluate(budgets, reached.Alerts,
            Snapshot(3 * GiB) with { TrackingStarted = Now }, null, Today, Now).NewlyReached, "A restarted service history re-arms alerts.");
    }

    [TestMethod]
    public void RollingBudgetsUseHysteresisAndApplicationBudgetsMatchOnlyTheirPath()
    {
        var budgets = DataUsageBudgets.Validate([
            Budget(Guid.NewGuid(), @"c:\apps\..\APPS\example.exe", "Rolling30Days", "All", 10 * GiB)
        ]);
        DataUsageSnapshot Rolling(long bytes) => new([
            new(@"C:\Apps\Example.exe", 0, 0, bytes, 0),
            new(@"C:\Apps\Other.exe", 100 * GiB, 0, 0, 0)
        ], Started, null, null);

        var reached = DataUsageBudgets.Evaluate(budgets, [], null, Rolling(10 * GiB), Today, Now);
        Assert.HasCount(1, reached.NewlyReached);
        var dipped = DataUsageBudgets.Evaluate(budgets, reached.Alerts, null, Rolling(9 * GiB + GiB / 2), Today, Now);
        Assert.IsEmpty(dipped.NewlyReached);
        Assert.HasCount(1, dipped.Alerts, "A small dip must not re-arm a rolling budget.");
        Assert.IsEmpty(DataUsageBudgets.Evaluate(budgets, dipped.Alerts, null, Rolling(10 * GiB), Today, Now).NewlyReached);

        var rearmed = DataUsageBudgets.Evaluate(budgets, dipped.Alerts, null, Rolling(8 * GiB), Today, Now);
        Assert.IsEmpty(rearmed.Alerts);
        Assert.HasCount(1, DataUsageBudgets.Evaluate(budgets, rearmed.Alerts, null, Rolling(11 * GiB), Today, Now).NewlyReached);
    }

    [TestMethod]
    public void UnavailableOrPartialUsageIsExplicitAndNeverAlerts()
    {
        var budgets = DataUsageBudgets.Validate([Budget(Guid.NewGuid(), null, "Today", "Internet", GiB)]);
        var unavailable = DataUsageBudgets.Evaluate(budgets, [], new([], null, "Service unavailable.", null), null, Today, Now);
        Assert.IsEmpty(unavailable.NewlyReached);
        Assert.IsNull(unavailable.Statuses[0].UsedBytes);
        StringAssert.Contains(unavailable.Statuses[0].Text, "Usage unavailable: Service unavailable.");

        var partial = DataUsageBudgets.Evaluate(budgets, [],
            new([new("[System]", 10, 0, 0, 0)], Now.AddHours(-1), null, "Some network events were lost."), null, Today, Now);
        StringAssert.Contains(partial.Statuses[0].Text, "Tracking began");
        StringAssert.Contains(partial.Statuses[0].Text, "Some network events were lost.");

        var notification = DataUsageBudgets.Compose(DataUsageBudgets.Evaluate(budgets, [], Snapshot(2 * GiB), null, Today, Now).NewlyReached);
        StringAssert.Contains(notification.Message, "Alert only: nothing was blocked or throttled.");
    }

    [TestMethod]
    public void CreatingBudgetsRejectsInvalidInputAndDuplicates()
    {
        var existing = DataUsageBudgets.Validate([Budget(Guid.NewGuid(), null, "Today", "Internet", GiB)]);
        Assert.IsNotNull(DataUsageBudgets.TryCreate("Example.exe", 0, 0, 1, 1, existing, out _));
        Assert.IsNotNull(DataUsageBudgets.TryCreate(null, 0, 0, 0, 1, existing, out _));
        Assert.IsNotNull(DataUsageBudgets.TryCreate(null, 0, 0, double.NaN, 1, existing, out _));
        Assert.AreEqual("An identical budget already exists.", DataUsageBudgets.TryCreate(null, 0, 0, 1, 1, existing, out _));
        Assert.IsNull(DataUsageBudgets.TryCreate(@"C:\Apps\Example.exe", 1, 1, 500, 0, existing, out var created));
        Assert.AreEqual(500L * 1024 * 1024, created!.ThresholdBytes);
        Assert.AreEqual(nameof(DataUsageBudgetPeriod.Rolling30Days), created.Period);
    }

    [TestMethod]
    public async Task MonitorPersistsCrossingStateSoARestartDoesNotRepeatTheAlert()
    {
        var directory = Path.Combine(Path.GetTempPath(), "TinyWallBudgets-" + Guid.NewGuid());
        var path = Path.Combine(directory, "options.json");
        try
        {
            var options = new OptionsService(path);
            await options.UpdateAsync(current => current with
            {
                DataUsageBudgets = [Budget(Guid.NewGuid(), null, "Today", "Internet", GiB)]
            });
            var reads = new List<DataUsagePeriod>();
            Task<DataUsageSnapshot> Read(DataUsagePeriod period)
            {
                reads.Add(period);
                return Task.FromResult(Snapshot(2 * GiB));
            }

            var notifications = new List<DataUsageBudgetNotification>();
            var monitor = new DataUsageBudgetMonitor(Read, options, value => value, () => Now);
            monitor.BudgetsReached += notifications.Add;
            await monitor.EvaluateAsync();
            await monitor.EvaluateAsync();
            Assert.HasCount(1, notifications);
            CollectionAssert.AreEqual(new[] { DataUsagePeriod.Today, DataUsagePeriod.Today }, reads);
            Assert.HasCount(1, (await options.LoadAsync()).DataUsageBudgetAlerts!);

            var restarted = new DataUsageBudgetMonitor(Read, new OptionsService(path), value => value, () => Now);
            restarted.BudgetsReached += notifications.Add;
            await restarted.EvaluateAsync();
            Assert.HasCount(1, notifications);
            Assert.IsTrue(restarted.Statuses.Single().Reached);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    private static DataUsageSnapshot Snapshot(long received, long sent = 0) =>
        new([new(@"C:\Apps\Example.exe", received, sent, 5 * GiB, 0)], Started, null, null);

    private static DataUsageBudget Budget(Guid id, string? path, string period, string traffic, long threshold) => new()
    {
        Id = id,
        ApplicationPath = path,
        Period = period,
        Traffic = traffic,
        ThresholdBytes = threshold
    };
}

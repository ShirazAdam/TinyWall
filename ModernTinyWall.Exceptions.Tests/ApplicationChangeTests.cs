using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModernTinyWall.Models;
using ModernTinyWall.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace ModernTinyWall.Exceptions.Tests;

[TestClass]
public sealed class ApplicationChangeTests
{
    private const string AppPath = @"C:\Apps\Example\example.exe";
    private const string OtherPath = @"C:\Apps\Other\other.exe";
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static ExecutableIdentity Signed(string hash, string publisher = "Example Ltd") =>
        new(hash, 100, ApplicationSignatureState.Valid, publisher, "THUMB" + hash);

    private static ExecutableIdentity Unsigned(string hash) => new(hash, 100, ApplicationSignatureState.Missing, null, null);

    private static ExecutableIdentity Untrusted(string hash) => new(hash, 100, ApplicationSignatureState.NotTrusted, null, null);

    private static ApplicationIdentityReading Reading(ExecutableIdentity identity) => new(identity, null);

    #region Evaluation

    [TestMethod]
    public void ClassifiesChangesWithoutSuspicionForSamePublisherUpdates()
    {
        Assert.AreEqual(ApplicationChangeKind.RoutineUpdate, ApplicationChangeEvaluator.Classify(Signed("A"), Signed("B")));
        Assert.AreEqual(ApplicationChangeKind.PublisherChanged, ApplicationChangeEvaluator.Classify(Signed("A"), Signed("B", "Someone Else")));
        Assert.AreEqual(ApplicationChangeKind.NowSigned, ApplicationChangeEvaluator.Classify(Unsigned("A"), Signed("B")));
        Assert.AreEqual(ApplicationChangeKind.SignatureRemoved, ApplicationChangeEvaluator.Classify(Signed("A"), Unsigned("B")));
        Assert.AreEqual(ApplicationChangeKind.SignatureNotTrusted, ApplicationChangeEvaluator.Classify(Signed("A"), Untrusted("A")));
        Assert.AreEqual(ApplicationChangeKind.UnsignedChanged, ApplicationChangeEvaluator.Classify(Unsigned("A"), Unsigned("B")));
    }

    [TestMethod]
    public void FirstReadingIsASilentBaselineAndFailuresKeepNothing()
    {
        var baseline = ApplicationChangeEvaluator.Evaluate(null, AppPath, Reading(Signed("A")), Now);
        Assert.AreEqual(ApplicationCheckOutcome.BaselineRecorded, baseline.Outcome);
        Assert.IsFalse(baseline.ShouldNotify);

        var failed = ApplicationChangeEvaluator.Evaluate(null, AppPath, ApplicationIdentityReading.Failed("access to the file was denied."), Now);
        Assert.AreEqual(ApplicationCheckOutcome.UnableToVerify, failed.Outcome);
        Assert.IsNull(failed.Record);
        Assert.IsFalse(failed.ShouldNotify);
    }

    [TestMethod]
    public void RoutineUpdateNotifiesOnceAndAdvancesTheBaseline()
    {
        var record = ApplicationChangeEvaluator.Evaluate(null, AppPath, Reading(Signed("A")), Now).Record!;
        var update = ApplicationChangeEvaluator.Evaluate(record, AppPath, Reading(Signed("B")), Now.AddHours(1));

        Assert.AreEqual(ApplicationCheckOutcome.Changed, update.Outcome);
        Assert.IsTrue(update.ShouldNotify);
        Assert.AreEqual("B", update.Record!.Baseline.Sha256);
        Assert.IsNull(update.Record.Pending);
        Assert.IsTrue(update.Record.NeedsReview);
        StringAssert.Contains(ApplicationChangeEvaluator.Describe(update.Record), "routine update");

        var again = ApplicationChangeEvaluator.Evaluate(update.Record, AppPath, Reading(Signed("B")), Now.AddHours(2));
        Assert.AreEqual(ApplicationCheckOutcome.Unchanged, again.Outcome);
        Assert.IsFalse(again.ShouldNotify);
        Assert.IsTrue(again.Record!.NeedsReview);
    }

    [TestMethod]
    public void OtherChangesStayPendingAndRepeatedObservationsAreSuppressed()
    {
        var record = ApplicationChangeEvaluator.Evaluate(null, AppPath, Reading(Signed("A")), Now).Record!;
        var changed = ApplicationChangeEvaluator.Evaluate(record, AppPath, Reading(Unsigned("B")), Now.AddHours(1));

        Assert.AreEqual(ApplicationChangeKind.SignatureRemoved, changed.Record!.Change);
        Assert.AreEqual("A", changed.Record.Baseline.Sha256);
        Assert.AreEqual("B", changed.Record.Pending?.Sha256);

        var repeated = ApplicationChangeEvaluator.Evaluate(changed.Record, AppPath, Reading(Unsigned("B")), Now.AddHours(2));
        Assert.AreEqual(ApplicationCheckOutcome.AlreadyReported, repeated.Outcome);
        Assert.IsFalse(repeated.ShouldNotify);

        var different = ApplicationChangeEvaluator.Evaluate(repeated.Record, AppPath, Reading(Unsigned("C")), Now.AddHours(3));
        Assert.IsTrue(different.ShouldNotify);

        var reverted = ApplicationChangeEvaluator.Evaluate(different.Record, AppPath, Reading(Signed("A")), Now.AddHours(4));
        Assert.AreEqual(ApplicationCheckOutcome.Unchanged, reverted.Outcome);
        Assert.IsNull(reverted.Record!.Pending);
        Assert.IsNull(reverted.Record.Change);
    }

    [TestMethod]
    public void UnverifiableReadingNeverReportsAChange()
    {
        var record = ApplicationChangeEvaluator.Evaluate(null, AppPath, Reading(Signed("A")), Now).Record!;
        var result = ApplicationChangeEvaluator.Evaluate(record, AppPath,
            ApplicationIdentityReading.Failed("the signer's revocation status was not available offline, so the signature could not be checked."), Now.AddHours(1));

        Assert.AreEqual(ApplicationCheckOutcome.UnableToVerify, result.Outcome);
        Assert.IsFalse(result.ShouldNotify);
        Assert.AreEqual("A", result.Record!.Baseline.Sha256);
        Assert.IsNull(result.Record.Change);
        StringAssert.Contains(ApplicationChangeEvaluator.Describe(result.Record), "Unable to verify");
    }

    [TestMethod]
    public void MarkReviewedAcceptsOnlyTheReviewedIdentity()
    {
        var record = ApplicationChangeEvaluator.Evaluate(null, AppPath, Reading(Signed("A")), Now).Record!;
        var changed = ApplicationChangeEvaluator.Evaluate(record, AppPath, Reading(Signed("B", "Someone Else")), Now).Record!;

        Assert.IsNull(ApplicationChangeEvaluator.MarkReviewed(changed, Signed("C", "Someone Else"), Now));
        var reviewed = ApplicationChangeEvaluator.MarkReviewed(changed, changed.Pending, Now)!;
        Assert.AreEqual("B", reviewed.Baseline.Sha256);
        Assert.IsNull(reviewed.Pending);
        Assert.IsFalse(reviewed.NeedsReview);
        Assert.IsNull(ApplicationChangeEvaluator.MarkReviewed(record, null, Now), "Nothing to review.");
    }

    [TestMethod]
    public void DescriptionsMakeNoMalwareClaim()
    {
        var record = ApplicationChangeEvaluator.Evaluate(null, AppPath, Reading(Signed("A")), Now).Record!;
        foreach (var current in new[] { Signed("B"), Signed("B", "Other"), Unsigned("B"), Untrusted("B") })
        {
            var text = ApplicationChangeEvaluator.Describe(ApplicationChangeEvaluator.Evaluate(record, AppPath, Reading(current), Now).Record!);
            foreach (var word in new[] { "malware", "malicious", "unsafe", "infected", "virus" })
                Assert.IsFalse(text.Contains(word, StringComparison.OrdinalIgnoreCase), text);
        }
    }

    #endregion

    #region Notifications

    [TestMethod]
    public void NotificationsRespectOptInSnoozeExclusionsAndInterval()
    {
        var queue = new ApplicationChangeNotificationQueue();
        var notice = new ApplicationChangeNotice(AppPath, ApplicationChangeKind.RoutineUpdate, Now);
        queue.Add([notice], Now);
        Assert.IsNull(queue.TryTakeNotification(Now), "Disabled by default.");

        queue.Configure(true, [OtherPath], Now.AddHours(1));
        queue.Add([notice], Now);
        Assert.IsNull(queue.TryTakeNotification(Now), "Snoozed observations are not announced later.");
        Assert.IsNull(queue.TryTakeNotification(Now.AddHours(2)));

        queue.Configure(true, [OtherPath], null);
        queue.Add([notice, notice with { Path = OtherPath }], Now);
        var first = queue.TryTakeNotification(Now);
        Assert.AreEqual(1, first?.Count);
        Assert.AreEqual("Application with an exception updated", first?.Title);
        StringAssert.Contains(first!.Message, "Firewall rules have not been changed");

        queue.Add([notice with { Kind = ApplicationChangeKind.PublisherChanged }], Now.AddMinutes(1));
        Assert.IsNull(queue.TryTakeNotification(Now.AddMinutes(1)));
        Assert.AreEqual("Application with an exception changed", queue.TryTakeNotification(Now.AddMinutes(6))?.Title);
    }

    #endregion

    #region Store

    [TestMethod]
    public void StorePersistsPrunesBoundsAndClears()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "identities.json");
        var store = new ApplicationIdentityStore(path);
        store.Apply(AppPath, Reading(Signed("A")), Now);
        store.Apply(OtherPath, Reading(Unsigned("X")), Now);
        Assert.AreEqual(2, new ApplicationIdentityStore(path).Read().Count);

        var changed = store.Apply(AppPath, Reading(Signed("B", "Someone Else")), Now);
        Assert.IsTrue(changed.ShouldNotify);
        Assert.IsTrue(store.MarkReviewed(AppPath, changed.Record!.Pending, Now));
        Assert.AreEqual("B", store.Read().Single(record => record.Path == AppPath).Baseline.Sha256);

        Assert.AreEqual(1, store.Prune(new HashSet<string>([AppPath.ToUpperInvariant()], StringComparer.OrdinalIgnoreCase)));
        Assert.AreEqual(AppPath, store.Read().Single().Path);

        for (var index = 0; index < ApplicationIdentityStore.MaximumRecords + 5; index++)
            store.Apply($@"C:\Apps\{index}\app.exe", Reading(Unsigned(index.ToString())), Now.AddSeconds(index));
        Assert.AreEqual(ApplicationIdentityStore.MaximumRecords, store.Read().Count);

        store.Clear();
        Assert.IsFalse(File.Exists(path));
        Assert.AreEqual(0, store.Read().Count);
    }

    [TestMethod]
    public void CorruptStoreIsReportedRatherThanTreatedAsChanges()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "identities.json");
        File.WriteAllText(path, """[{"Path":"C:\\a.exe","Baseline":null}]""");

        Assert.ThrowsExactly<InvalidDataException>(() => new ApplicationIdentityStore(path).Read());
    }

    #endregion

    #region Monitor

    [TestMethod]
    public async Task MonitorChecksOnlyOptedInEligibleApplications()
    {
        using var directory = new TemporaryDirectory();
        var fixture = new MonitorFixture(directory.Path);
        await fixture.Monitor.ObserveAsync([AppPath]);
        Assert.AreEqual(0, fixture.Reads.Count, "Off until opted in.");

        fixture.Monitor.Configure(new ModernTinyWallOptions { CollectConnectionHistory = true, NotifyApplicationChanges = true, ConnectionHistoryExcludedPaths = [OtherPath] });
        await fixture.Monitor.ObserveAsync([AppPath, OtherPath, @"C:\Apps\NoRule\none.exe", "chrome.exe"]);
        CollectionAssert.AreEqual(new[] { AppPath }, fixture.Reads);
        Assert.AreEqual(1, fixture.Monitor.GetRecords().Count);
        Assert.IsNull(fixture.Monitor.Notifications.TryTakeNotification(fixture.Now), "The baseline is silent.");

        fixture.Identity = Signed("B");
        await fixture.Monitor.ObserveAsync([AppPath]);
        Assert.AreEqual(1, fixture.Reads.Count, "Unchanged files are not re-read before the recheck interval.");

        fixture.Stamp = (200, DateTime.UnixEpoch.AddDays(1));
        var ready = 0;
        fixture.Monitor.NotificationReady += () => ready++;
        await fixture.Monitor.ObserveAsync([AppPath]);
        Assert.AreEqual(2, fixture.Reads.Count);
        Assert.AreEqual(1, ready);
        Assert.IsNotNull(fixture.Monitor.Notifications.TryTakeNotification(fixture.Now));

        fixture.Now += ApplicationChangeMonitor.RecheckInterval;
        await fixture.Monitor.ObserveAsync([AppPath]);
        Assert.AreEqual(3, fixture.Reads.Count);
        Assert.AreEqual(1, ready, "The same identity is not announced again.");
    }

    [TestMethod]
    public async Task MonitorReportsUnverifiableAndUnreadableStates()
    {
        using var directory = new TemporaryDirectory();
        var fixture = new MonitorFixture(directory.Path);
        fixture.Monitor.Configure(new ModernTinyWallOptions { CollectConnectionHistory = true, NotifyApplicationChanges = true });
        fixture.Failure = "access to the file was denied.";
        await fixture.Monitor.ObserveAsync([AppPath]);
        Assert.AreEqual(0, fixture.Monitor.GetRecords().Count);
        Assert.AreEqual(AppPath, fixture.Monitor.GetUnverified().Single().Path);
        var rows = ApplicationChangeRow.Build(fixture.Monitor.GetRecords(), fixture.Monitor.GetUnverified());
        StringAssert.Contains(rows.Single().Title, "Unable to verify");

        fixture.RulesFail = true;
        fixture.Now += ApplicationChangeMonitor.RuleCacheLifetime;
        await fixture.Monitor.ObserveAsync([AppPath]);
        StringAssert.Contains(fixture.Monitor.Problem!, "exceptions could not be read");
        Assert.AreEqual(1, fixture.Reads.Count);

        fixture.Monitor.Configure(new ModernTinyWallOptions { CollectConnectionHistory = false, NotifyApplicationChanges = true });
        Assert.IsFalse(fixture.Monitor.IsEnabled, "Change checks need connection history.");
        Assert.AreEqual(0, fixture.Monitor.GetUnverified().Count);
    }

    [TestMethod]
    public void EligiblePathsComeFromExecutableAndServiceExceptionsOnly()
    {
        var paths = ApplicationChangeMonitor.GetEligiblePaths([
            new ExceptionRow(Guid.NewGuid(), "Example", "Executable", AppPath, "Unrestricted", "Today"),
            new ExceptionRow(Guid.NewGuid(), "Service", "Executable", OtherPath, "TCP", "Today", ServiceName: "svc"),
            new ExceptionRow(Guid.NewGuid(), "Store app", "Package", "S-1-15-2-1", "Unrestricted", "Today"),
            new ExceptionRow(Guid.NewGuid(), "All", "Global", "*", "Unrestricted", "Today"),
            new ExceptionRow(Guid.NewGuid(), "Relative", "Executable", "app.exe", "Unrestricted", "Today")]);

        CollectionAssert.AreEquivalent(new[] { AppPath, OtherPath }, paths.ToArray());
    }

    #endregion

    #region Reader

    [TestMethod]
    public void ReaderHashesUnsignedFilesAndReportsMissingFiles()
    {
        using var directory = new TemporaryDirectory();
        var file = Path.Combine(directory.Path, "tool.exe");
        File.WriteAllBytes(file, [1, 2, 3, 4]);

        var reading = ApplicationIdentityReader.Read(file);
        Assert.IsNull(reading.Problem);
        Assert.AreEqual(ApplicationSignatureState.Missing, reading.Identity!.Signature);
        Assert.AreEqual(Convert.ToHexString(SHA256.HashData(new byte[] { 1, 2, 3, 4 })), reading.Identity.Sha256);
        Assert.AreEqual(4, reading.Identity.Length);

        var missing = ApplicationIdentityReader.Read(Path.Combine(directory.Path, "missing.exe"));
        Assert.IsNull(missing.Identity);
        StringAssert.Contains(missing.Problem!, "not found");
    }

    [TestMethod]
    public void ReaderReadsTheTrustedSignerOfASignedFile()
    {
        var reading = ApplicationIdentityReader.Read(typeof(object).Assembly.Location);
        if (reading.Identity is null)
            Assert.Inconclusive($"The runtime library could not be verified here: {reading.Problem}");
        if (reading.Identity.Signature != ApplicationSignatureState.Valid)
            Assert.Inconclusive("The runtime library on this machine has no trusted embedded signature.");

        StringAssert.Contains(reading.Identity.Publisher!, "(Microsoft Corporation)");
        Assert.AreEqual(64, reading.Identity.SignerThumbprint!.Length);
    }

    #endregion

    private sealed class MonitorFixture
    {
        public MonitorFixture(string directory) =>
            Monitor = new ApplicationChangeMonitor(_ => RulesFail
                    ? Task.FromException<IReadOnlyList<ExceptionRow>>(new InvalidOperationException("service unavailable"))
                    : Task.FromResult<IReadOnlyList<ExceptionRow>>([
                        new ExceptionRow(Guid.NewGuid(), "Example", "Executable", AppPath, "Unrestricted", "Today"),
                        new ExceptionRow(Guid.NewGuid(), "Other", "Executable", OtherPath, "Unrestricted", "Today")]),
                new ApplicationIdentityStore(Path.Combine(directory, "identities.json")),
                path =>
                {
                    Reads.Add(path);
                    return Failure is { } failure ? ApplicationIdentityReading.Failed(failure) : new(Identity, null);
                },
                _ => Stamp,
                () => Now);

        public ApplicationChangeMonitor Monitor { get; }
        public List<string> Reads { get; } = [];
        public ExecutableIdentity Identity { get; set; } = Signed("A");
        public string? Failure { get; set; }
        public bool RulesFail { get; set; }
        public (long Length, DateTime LastWriteUtc)? Stamp { get; set; } = (100, DateTime.UnixEpoch);
        public DateTimeOffset Now { get; set; } = ApplicationChangeTests.Now;
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ModernTinyWall-ApplicationChange-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, true);
            }
            catch (IOException)
            {
            }
        }
    }
}

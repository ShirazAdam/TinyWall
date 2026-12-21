using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModernTinyWall.TinyWall;

namespace ModernTinyWall.Exceptions.Tests;

[TestClass]
public sealed class RuleChangeHistoryTests
{
    private string _directory = null!;
    private string HistoryPath => Path.Combine(_directory, "history.json");
    private readonly Reviewer _reviewer = new();
    private readonly Client _client = new();

    [TestInitialize]
    public void Initialise()
    {
        _directory = Path.Combine(Path.GetTempPath(), $"TinyWall.RuleHistory.{Guid.NewGuid():N}");
        Directory.CreateDirectory(_directory);
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_directory, true);

    private TinyWallExceptionStore Store() => new(_client, _reviewer, HistoryPath);
    private static ExceptionEditRequest Request() => new("Executable", "Example", @"C:\app.exe", "Unrestricted");

    [TestMethod]
    public async Task ConfirmedChangeCanBeUndoneAfterReopeningHistory()
    {
        var result = await Store().AddExceptionAsync(Request());
        Assert.IsTrue(result.Success, result.Message);
        StringAssert.Contains(_reviewer.Preview, @"C:\app.exe");
        StringAssert.Contains(_reviewer.Preview, "inbound and outbound");
        StringAssert.Contains(_reviewer.Preview, "permanent");
        var reopened = Store();
        var record = (await reopened.GetRuleChangeHistoryAsync()).Single();
        Assert.AreEqual("Applied", record.Status);
        Assert.IsTrue(record.CanUndo);
        Assert.HasCount(1, _client.Config.ActiveProfile.AppExceptions);
        var undo = await reopened.UndoRuleChangeAsync(record.Id);
        Assert.IsTrue(undo.Success, undo.Message);
        Assert.IsEmpty(_client.Config.ActiveProfile.AppExceptions);
        Assert.AreEqual("Undone", (await reopened.GetRuleChangeHistoryAsync()).Single().Status);
        Assert.IsFalse((await reopened.UndoRuleChangeAsync(record.Id)).Success);
    }

    [TestMethod]
    public async Task CancellationOrUnavailableHistoryNeverSendsChanges()
    {
        _reviewer.Approve = false;
        var cancelled = await Store().AddExceptionAsync(Request());
        Assert.IsFalse(cancelled.Success);
        Assert.AreEqual(0, _client.Writes);
        Assert.IsEmpty(await Store().GetRuleChangeHistoryAsync());
        _reviewer.Approve = true;
        var invalid = new TinyWallExceptionStore(_client, _reviewer, _directory);
        var failed = await invalid.AddExceptionAsync(Request());
        Assert.IsFalse(failed.Success);
        Assert.AreEqual(0, _client.Writes);
    }

    [TestMethod]
    public async Task InterveningChangesAreNeverOverwrittenEvenWhenRevisionIsUnchanged()
    {
        var store = Store();
        Assert.IsTrue((await store.AddExceptionAsync(Request())).Success);
        var record = (await store.GetRuleChangeHistoryAsync()).Single();
        _client.Config.Blocklists.EnableHostsBlocklist = true;
        var stale = (await store.GetRuleChangeHistoryAsync()).Single();
        Assert.IsFalse(stale.CanUndo);
        StringAssert.Contains(stale.UndoAvailability, "changed");
        var result = await store.UndoRuleChangeAsync(record.Id);
        Assert.IsFalse(result.Success);
        Assert.IsTrue(_client.Config.Blocklists.EnableHostsBlocklist);
        Assert.HasCount(1, _client.Config.ActiveProfile.AppExceptions);
        Assert.AreEqual(1, _client.Writes);
        Assert.AreEqual("Conflict", (await store.GetRuleChangeHistoryAsync()).Single().Status);
    }

    [TestMethod]
    public async Task RacingServiceChangeIsRejectedByCompareAndSwap()
    {
        var store = Store();
        Assert.IsTrue((await store.AddExceptionAsync(Request())).Success);
        var record = (await store.GetRuleChangeHistoryAsync()).Single();
        _client.ChangeBeforeNextWrite = true;
        var undo = await store.UndoRuleChangeAsync(record.Id);
        Assert.IsFalse(undo.Success);
        Assert.IsTrue(_client.Config.Blocklists.EnableHostsBlocklist);
        Assert.HasCount(1, _client.Config.ActiveProfile.AppExceptions);
        Assert.AreEqual("Conflict", (await store.GetRuleChangeHistoryAsync()).Single().Status);
    }

    [TestMethod]
    public async Task UnconfirmedWriteAndUndoAreNotOfferedAgain()
    {
        var store = Store();
        _client.UnconfirmedNextWrite = true;
        Assert.IsFalse((await store.AddExceptionAsync(Request())).Success);
        var uncertain = (await store.GetRuleChangeHistoryAsync()).Single();
        Assert.AreEqual("Outcome unknown", uncertain.Status);
        Assert.IsFalse((await store.UndoRuleChangeAsync(uncertain.Id)).Success);

        Assert.IsTrue((await store.AddExceptionAsync(new ExceptionEditRequest("Executable", "Other", @"C:\other.exe", "Hard block"))).Success);
        var applied = (await store.GetRuleChangeHistoryAsync()).First();
        _client.UnconfirmedNextWrite = true;
        Assert.IsFalse((await store.UndoRuleChangeAsync(applied.Id)).Success);
        Assert.AreEqual("Undo outcome unknown", (await store.GetRuleChangeHistoryAsync()).First().Status);
        Assert.IsFalse((await store.UndoRuleChangeAsync(applied.Id)).Success);
    }

    [TestMethod]
    public async Task UndoNeverRestoresAnExpiredTemporaryException()
    {
        var temporary = new FirewallExceptionV3(new ExecutableSubject(@"C:\temporary.exe"), HardBlockPolicy.Instance)
        {
            Timer = AppExceptionTimer.FOR_5_MINUTES,
            CreationDate = DateTime.Now.AddMinutes(-6)
        };
        _client.Config.ActiveProfile.AppExceptions.Add(temporary);
        var store = Store();
        Assert.IsTrue((await store.RemoveExceptionAsync(temporary.Id)).Success);
        var record = (await store.GetRuleChangeHistoryAsync()).Single();
        Assert.IsFalse(record.CanUndo);
        var result = await store.UndoRuleChangeAsync(record.Id);
        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "expired temporary");
        Assert.IsEmpty(_client.Config.ActiveProfile.AppExceptions);
        Assert.AreEqual(1, _client.Writes);
    }

    [TestMethod]
    public async Task HistoryDoesNotOfferUndoWhenServiceCannotBeRead()
    {
        var store = Store();
        Assert.IsTrue((await store.AddExceptionAsync(Request())).Success);
        _client.Unavailable = true;
        var record = (await store.GetRuleChangeHistoryAsync()).Single();
        Assert.IsFalse(record.CanUndo);
        StringAssert.Contains(record.UndoAvailability, "unavailable");
        Assert.IsFalse((await store.UndoRuleChangeAsync(record.Id)).Success);
        Assert.AreEqual("Applied", (await store.GetRuleChangeHistoryAsync()).Single().Status);
        _client.Unavailable = false;
        Assert.IsTrue((await store.GetRuleChangeHistoryAsync()).Single().CanUndo);
    }

    [TestMethod]
    public async Task SuccessfulServiceWriteWithFailedJournalFinalisationIsNeverOfferedForUndo()
    {
        var store = Store();
        FileStream? heldLock = null;
        try
        {
            _client.AfterNextWrite = () => heldLock = new FileStream(HistoryPath + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var result = await store.AddExceptionAsync(Request());
            Assert.IsTrue(result.Success);
            Assert.IsTrue(result.HasWarning);
            StringAssert.Contains(result.Message, "undo is unavailable");
        }
        finally
        {
            heldLock?.Dispose();
        }
        var record = (await store.GetRuleChangeHistoryAsync()).Single();
        Assert.AreEqual("Preparing", record.Status);
        Assert.IsFalse(record.CanUndo);
        Assert.HasCount(1, _client.Config.ActiveProfile.AppExceptions);
    }

    [TestMethod]
    public async Task MissingServiceRevisionIsReportedAndNotOfferedForUndo()
    {
        var store = Store();
        _client.OmitNextRevision = true;
        var result = await store.AddExceptionAsync(Request());
        Assert.IsTrue(result.Success);
        Assert.IsTrue(result.HasWarning);
        StringAssert.Contains(result.Message, "undo is unavailable");
        var record = (await store.GetRuleChangeHistoryAsync()).Single();
        Assert.AreEqual("Applied; undo unavailable", record.Status);
        Assert.IsFalse(record.CanUndo);
    }

    private sealed class Reviewer : IRuleChangeReviewer
    {
        public bool Approve { get; set; } = true;
        public string Preview { get; private set; } = "";
        public bool Confirm(string preview) { Preview = preview; return Approve; }
    }

    private sealed class Client : IExceptionSettingsClient
    {
        public ServerConfiguration Config { get; private set; } = new() { ActiveProfileName = "Default" };
        public Guid Revision { get; private set; } = Guid.NewGuid();
        public int Writes { get; private set; }
        public bool ChangeBeforeNextWrite { get; set; }
        public bool UnconfirmedNextWrite { get; set; }
        public bool Unavailable { get; set; }
        public bool OmitNextRevision { get; set; }
        public Action? AfterNextWrite { get; set; }

        public MessageType GetServerConfig(out ServerConfiguration? config, out ServerState? state, ref Guid clientChangeset)
        {
            config = Unavailable ? null : Copy(Config);
            state = null;
            if (Unavailable)
                return MessageType.COM_ERROR;
            clientChangeset = Revision;
            return MessageType.GET_SETTINGS;
        }

        public TwMessage SetServerConfig(ServerConfiguration config, Guid clientChangeset)
        {
            Writes++;
            if (ChangeBeforeNextWrite)
            {
                ChangeBeforeNextWrite = false;
                Config.Blocklists.EnableHostsBlocklist = true;
                Revision = Guid.NewGuid();
            }
            if (clientChangeset != Revision)
                return new TwMessagePutSettings(Revision, Copy(Config), null, true);
            Config = Copy(config);
            Revision = Guid.NewGuid();
            var afterWrite = AfterNextWrite;
            AfterNextWrite = null;
            afterWrite?.Invoke();
            if (UnconfirmedNextWrite)
            {
                UnconfirmedNextWrite = false;
                return TwMessageComError.Instance;
            }
            var responseRevision = OmitNextRevision ? Guid.Empty : Revision;
            OmitNextRevision = false;
            return new TwMessagePutSettings(responseRevision, Copy(Config), null, false);
        }

        private static ServerConfiguration Copy(ServerConfiguration config) =>
            SerialisationHelper.Deserialise(SerialisationHelper.Serialise(config), new ServerConfiguration());
    }
}

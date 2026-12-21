using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModernTinyWall.TinyWall;
using System;
using System.Threading;
using System.Threading.Tasks;

[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]

namespace ModernTinyWall.Exceptions.Tests;

[TestClass]
public sealed class TinyWallExceptionStoreTests
{
    [TestMethod]
    public async Task GetExceptionsWhenSettingsCannotBeLoadedThenThrows()
    {
        var client = new FakeExceptionSettingsClient(MessageType.COM_ERROR);
        var store = new TinyWallExceptionStore(client);

        try
        {
            await store.GetExceptionsAsync(new ExceptionQuery(string.Empty));
            Assert.Fail("Expected settings-load failure to be reported.");
        }
        catch (InvalidOperationException exception)
        {
            StringAssert.Contains(exception.Message, "Could not load TinyWall settings");
        }
    }

    [TestMethod]
    public async Task ApplyEntryActionWhenDuplicateIsNotReplacedThenReportsNoChange()
    {
        const string executablePath = @"C:\Program Files\App\app.exe";
        var client = new FakeExceptionSettingsClient(MessageType.GET_SETTINGS);
        client.Config.ActiveProfile.AppExceptions.Add(
            new FirewallExceptionV3(new ExecutableSubject(executablePath), HardBlockPolicy.Instance));
        var store = new TinyWallExceptionStore(client);
        var request = new ExceptionEntryActionRequest(
            ExceptionEntryKind.Executable,
            ExceptionEntryPolicy.Allow,
            "app.exe",
            executablePath);

        var result = await store.ApplyEntryActionAsync(request, replaceExisting: false);

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "already exists");
        Assert.HasCount(1, client.Config.ActiveProfile.AppExceptions);
        Assert.IsFalse(client.SetConfigCalled);
    }

    [TestMethod]
    public async Task BulkRemovalRemovesOnlySelectedExceptions()
    {
        var client = new FakeExceptionSettingsClient(MessageType.GET_SETTINGS);
        var first = new FirewallExceptionV3(new ExecutableSubject(@"C:\first.exe"), HardBlockPolicy.Instance);
        var second = new FirewallExceptionV3(new ExecutableSubject(@"C:\second.exe"), HardBlockPolicy.Instance);
        var third = new FirewallExceptionV3(new ExecutableSubject(@"C:\third.exe"), HardBlockPolicy.Instance);
        client.Config.ActiveProfile.AppExceptions.AddRange([first, second, third]);

        var result = await new TinyWallExceptionStore(client).RemoveExceptionsAsync([first.Id, third.Id]);

        Assert.IsTrue(result.Success);
        Assert.IsTrue(client.SetConfigCalled);
        Assert.HasCount(1, client.Config.ActiveProfile.AppExceptions);
        Assert.AreEqual(second.Id, client.Config.ActiveProfile.AppExceptions[0].Id);
    }

    [TestMethod]
    public async Task BulkRemovalRejectsStaleSelectionWithoutSaving()
    {
        var client = new FakeExceptionSettingsClient(MessageType.GET_SETTINGS);
        var first = new FirewallExceptionV3(new ExecutableSubject(@"C:\first.exe"), HardBlockPolicy.Instance);
        client.Config.ActiveProfile.AppExceptions.Add(first);

        var result = await new TinyWallExceptionStore(client).RemoveExceptionsAsync([first.Id, Guid.NewGuid()]);

        Assert.IsFalse(result.Success);
        Assert.IsFalse(client.SetConfigCalled);
        Assert.HasCount(1, client.Config.ActiveProfile.AppExceptions);
    }

    [TestMethod]
    public async Task EditingExceptionPreservesIdentityForLocalTags()
    {
        var client = new FakeExceptionSettingsClient(MessageType.GET_SETTINGS);
        var original = new FirewallExceptionV3(new ExecutableSubject(@"C:\first.exe"), HardBlockPolicy.Instance);
        client.Config.ActiveProfile.AppExceptions.Add(original);

        var result = await new TinyWallExceptionStore(client).UpdateExceptionAsync(original.Id,
            new ExceptionEditRequest("Executable", "first", @"C:\first.exe", "Unrestricted"));

        Assert.IsTrue(result.Success);
        Assert.AreEqual(original.Id, client.Config.ActiveProfile.AppExceptions[0].Id);
        Assert.IsInstanceOfType<UnrestrictedPolicy>(client.Config.ActiveProfile.AppExceptions[0].Policy);
    }

    [TestMethod]
    public async Task ApplyEntryActionWhenDuplicateIsReplacedThenUpdatesPolicy()
    {
        const string executablePath = @"C:\Program Files\App\app.exe";
        var client = new FakeExceptionSettingsClient(MessageType.GET_SETTINGS);
        client.Config.ActiveProfile.AppExceptions.Add(
            new FirewallExceptionV3(new ExecutableSubject(executablePath), HardBlockPolicy.Instance));
        var store = new TinyWallExceptionStore(client);
        var request = new ExceptionEntryActionRequest(
            ExceptionEntryKind.Executable,
            ExceptionEntryPolicy.Allow,
            "app.exe",
            executablePath);

        var result = await store.ApplyEntryActionAsync(request, replaceExisting: true);

        Assert.IsTrue(result.Success);
        Assert.HasCount(1, client.Config.ActiveProfile.AppExceptions);
        Assert.IsInstanceOfType<TcpUdpPolicy>(client.Config.ActiveProfile.AppExceptions[0].Policy);
        Assert.IsTrue(client.SetConfigCalled);
    }

    [TestMethod]
    public async Task ApplyEntryActionWhenServiceIsLockedThenReportsFailure()
    {
        var client = new FakeExceptionSettingsClient(MessageType.GET_SETTINGS)
        {
            SetResponse = MessageType.RESPONSE_LOCKED
        };
        var store = new TinyWallExceptionStore(client);
        var request = new ExceptionEntryActionRequest(
            ExceptionEntryKind.Executable,
            ExceptionEntryPolicy.Allow,
            "app.exe",
            @"C:\Program Files\App\app.exe");

        var result = await store.ApplyEntryActionAsync(request, replaceExisting: false);

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "locked");
        Assert.IsTrue(client.SetConfigCalled);
    }

    [TestMethod]
    public async Task ApplyFirewallPromptWhenSettingsConflictThenReportsFailure()
    {
        var client = new FakeExceptionSettingsClient(MessageType.GET_SETTINGS) { SettingsConflict = true };
        var store = new TinyWallExceptionStore(client);

        var result = await store.ApplyFirewallPromptDecisionAsync(CreateBlockedOutboundEntry(), FirewallPromptDecision.AllowAlways);

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "changed");
    }

    [TestMethod]
    public async Task ApplyFirewallPromptAllowOnceThenAddsTemporaryDestinationRule()
    {
        var client = new FakeExceptionSettingsClient(MessageType.GET_SETTINGS);
        var store = new TinyWallExceptionStore(client);

        var result = await store.ApplyFirewallPromptDecisionAsync(CreateBlockedOutboundEntry(), FirewallPromptDecision.AllowOnce);

        Assert.IsTrue(result.Success);
        Assert.IsTrue(client.SetConfigCalled);
        Assert.HasCount(1, client.Config.ActiveProfile.AppExceptions);
        var exception = client.Config.ActiveProfile.AppExceptions[0];
        Assert.AreEqual(AppExceptionTimer.FOR_5_MINUTES, exception.Timer);
        var policy = Assert.IsInstanceOfType<RuleListPolicy>(exception.Policy);
        Assert.HasCount(1, policy.Rules);
        var rule = policy.Rules[0];
        Assert.AreEqual(RuleAction.Allow, rule.Action);
        Assert.AreEqual(RuleDirection.Out, rule.Direction);
        Assert.AreEqual(Protocol.TCP, rule.Protocol);
        Assert.AreEqual("203.0.113.8", rule.RemoteAddresses);
        Assert.AreEqual("443", rule.RemotePorts);
    }

    [TestMethod]
    [DataRow(AppExceptionTimer.FOR_30_MINUTES)]
    [DataRow(AppExceptionTimer.FOR_1_HOUR)]
    [DataRow(AppExceptionTimer.FOR_24_HOURS)]
    [DataRow(AppExceptionTimer.UNTIL_REBOOT)]
    public async Task ApplyFirewallPromptUsesSelectedTemporaryDuration(AppExceptionTimer duration)
    {
        var client = new FakeExceptionSettingsClient(MessageType.GET_SETTINGS);
        var store = new TinyWallExceptionStore(client);

        var result = await store.ApplyFirewallPromptDecisionAsync(
            CreateBlockedOutboundEntry(), FirewallPromptDecision.AllowOnce, duration);

        Assert.IsTrue(result.Success);
        Assert.AreEqual(duration, client.Config.ActiveProfile.AppExceptions[0].Timer);
    }

    [TestMethod]
    public async Task ApplyFirewallPromptRejectsUnsupportedTemporaryDuration()
    {
        var client = new FakeExceptionSettingsClient(MessageType.GET_SETTINGS);
        var store = new TinyWallExceptionStore(client);

        var result = await store.ApplyFirewallPromptDecisionAsync(
            CreateBlockedOutboundEntry(), FirewallPromptDecision.AllowOnce, AppExceptionTimer.Permanent);

        Assert.IsFalse(result.Success);
        Assert.IsFalse(client.SetConfigCalled);
    }

    [TestMethod]
    public async Task ApplyFirewallPromptAllowAlwaysThenAddsPermanentAppWideOutboundRule()
    {
        var client = new FakeExceptionSettingsClient(MessageType.GET_SETTINGS);
        var store = new TinyWallExceptionStore(client);

        var result = await store.ApplyFirewallPromptDecisionAsync(CreateBlockedOutboundEntry(), FirewallPromptDecision.AllowAlways);

        Assert.IsTrue(result.Success);
        Assert.HasCount(1, client.Config.ActiveProfile.AppExceptions);
        var exception = client.Config.ActiveProfile.AppExceptions[0];
        Assert.AreEqual(AppExceptionTimer.Permanent, exception.Timer);
        var policy = Assert.IsInstanceOfType<RuleListPolicy>(exception.Policy);
        Assert.HasCount(1, policy.Rules);
        var rule = policy.Rules[0];
        Assert.AreEqual(RuleAction.Allow, rule.Action);
        Assert.AreEqual(RuleDirection.Out, rule.Direction);
        Assert.AreEqual(Protocol.Any, rule.Protocol);
        Assert.IsNull(rule.RemoteAddresses);
        Assert.IsNull(rule.RemotePorts);
    }

    [TestMethod]
    public async Task ApplyFirewallPromptDestinationAlwaysThenAddsPermanentSpecificRule()
    {
        var client = new FakeExceptionSettingsClient(MessageType.GET_SETTINGS);
        var store = new TinyWallExceptionStore(client);

        var result = await store.ApplyFirewallPromptDecisionAsync(CreateBlockedOutboundEntry(), FirewallPromptDecision.AllowDestinationAlways);

        Assert.IsTrue(result.Success);
        var exception = client.Config.ActiveProfile.AppExceptions[0];
        Assert.AreEqual(AppExceptionTimer.Permanent, exception.Timer);
        var policy = Assert.IsInstanceOfType<RuleListPolicy>(exception.Policy);
        Assert.HasCount(1, policy.Rules);
        Assert.AreEqual(RuleDirection.Out, policy.Rules[0].Direction);
        Assert.AreEqual(Protocol.TCP, policy.Rules[0].Protocol);
        Assert.AreEqual("203.0.113.8", policy.Rules[0].RemoteAddresses);
        Assert.AreEqual("443", policy.Rules[0].RemotePorts);
    }

    [TestMethod]
    [DataRow(FirewallPromptDecision.AllowAlways)]
    [DataRow(FirewallPromptDecision.AllowDestinationAlways)]
    public async Task PermanentAllowReplacesExistingApplicationBlock(FirewallPromptDecision decision)
    {
        var client = new FakeExceptionSettingsClient(MessageType.GET_SETTINGS);
        client.Config.ActiveProfile.AppExceptions.Add(
            new FirewallExceptionV3(new ExecutableSubject(@"C:\Program Files\App\app.exe"), HardBlockPolicy.Instance));
        var store = new TinyWallExceptionStore(client);

        var result = await store.ApplyFirewallPromptDecisionAsync(CreateBlockedOutboundEntry(), decision);

        Assert.IsTrue(result.Success);
        Assert.HasCount(1, client.Config.ActiveProfile.AppExceptions);
        Assert.IsInstanceOfType<RuleListPolicy>(client.Config.ActiveProfile.AppExceptions[0].Policy);
    }

    [TestMethod]
    public async Task ApplicationAllowDoesNotRemoveServiceSpecificBlock()
    {
        var client = new FakeExceptionSettingsClient(MessageType.GET_SETTINGS);
        var serviceBlock = new FirewallExceptionV3(
            new ServiceSubject(@"C:\Program Files\App\app.exe", "ExampleService"), HardBlockPolicy.Instance);
        client.Config.ActiveProfile.AppExceptions.Add(serviceBlock);
        var store = new TinyWallExceptionStore(client);

        var result = await store.ApplyFirewallPromptDecisionAsync(CreateBlockedOutboundEntry(), FirewallPromptDecision.AllowAlways);

        Assert.IsTrue(result.Success);
        Assert.HasCount(2, client.Config.ActiveProfile.AppExceptions);
        CollectionAssert.Contains(client.Config.ActiveProfile.AppExceptions, serviceBlock);
    }

    [TestMethod]
    public async Task ApplyFirewallPromptDenyAlwaysThenAddsAppWideBlock()
    {
        var client = new FakeExceptionSettingsClient(MessageType.GET_SETTINGS);
        var store = new TinyWallExceptionStore(client);

        var result = await store.ApplyFirewallPromptDecisionAsync(CreateBlockedOutboundEntry(), FirewallPromptDecision.DenyAlways);

        Assert.IsTrue(result.Success);
        Assert.HasCount(1, client.Config.ActiveProfile.AppExceptions);
        Assert.IsInstanceOfType<HardBlockPolicy>(client.Config.ActiveProfile.AppExceptions[0].Policy);
    }

    [TestMethod]
    public async Task ApplyFirewallPromptDenyOnceThenDoesNotPersistAnException()
    {
        var client = new FakeExceptionSettingsClient(MessageType.GET_SETTINGS);
        var store = new TinyWallExceptionStore(client);

        var result = await store.ApplyFirewallPromptDecisionAsync(CreateBlockedOutboundEntry(), FirewallPromptDecision.DenyOnce);

        Assert.IsTrue(result.Success);
        Assert.IsFalse(client.SetConfigCalled);
        Assert.IsEmpty(client.Config.ActiveProfile.AppExceptions);
    }

    [TestMethod]
    public async Task UpdateExceptionWhenEntryExistsThenUpdatesIt()
    {
        const string executablePath = @"C:\Program Files\App\app.exe";
        var client = new FakeExceptionSettingsClient(MessageType.GET_SETTINGS);
        var existing = new FirewallExceptionV3(new ExecutableSubject(executablePath), HardBlockPolicy.Instance);
        client.Config.ActiveProfile.AppExceptions.Add(existing);
        var store = new TinyWallExceptionStore(client);

        var result = await store.UpdateExceptionAsync(
            existing.Id,
            new ExceptionEditRequest("Executable", "app.exe", executablePath, "TCP/UDP", RemoteTcpPorts: "443"));

        Assert.IsTrue(result.Success);
        Assert.AreEqual("TCP", ExceptionDescriptor.CreateRow(client.Config.ActiveProfile.AppExceptions[0]).Policy);
        Assert.IsTrue(client.SetConfigCalled);
    }

    [TestMethod]
    public async Task ApplyEntryActionWhenCancelledThenDoesNotContactService()
    {
        var client = new FakeExceptionSettingsClient(MessageType.GET_SETTINGS);
        var store = new TinyWallExceptionStore(client);
        using var cancellationTokenSource = new CancellationTokenSource();
        cancellationTokenSource.Cancel();

        try
        {
            await store.ApplyEntryActionAsync(
                new ExceptionEntryActionRequest(
                    ExceptionEntryKind.Executable,
                    ExceptionEntryPolicy.Allow,
                    "app.exe",
                    @"C:\Program Files\App\app.exe"),
                replaceExisting: false,
                cancellationToken: cancellationTokenSource.Token);
            Assert.Fail("Expected the operation to be cancelled.");
        }
        catch (OperationCanceledException)
        {
            Assert.IsFalse(client.GetConfigCalled);
        }
    }

    internal sealed class FakeExceptionSettingsClient(MessageType getResponse) : IExceptionSettingsClient
    {
        public ServerConfiguration Config { get; } = new()
        {
            ActiveProfileName = "Default"
        };

        public bool SetConfigCalled { get; private set; }
        public bool GetConfigCalled { get; private set; }
        public MessageType SetResponse { get; set; } = MessageType.PUT_SETTINGS;
        public bool SettingsConflict { get; set; }

        public MessageType GetServerConfig(
            out ServerConfiguration? serverConfig,
            out ServerState? serverState,
            ref Guid clientChangeset)
        {
            GetConfigCalled = true;
            serverState = null;
            serverConfig = getResponse == MessageType.GET_SETTINGS ? Config : null;
            return getResponse;
        }

        public TwMessage SetServerConfig(ServerConfiguration serverConfig, Guid clientChangeset)
        {
            SetConfigCalled = true;
            return SetResponse switch
            {
                MessageType.RESPONSE_LOCKED => TwMessageLocked.Instance,
                MessageType.COM_ERROR => TwMessageComError.Instance,
                MessageType.PUT_SETTINGS when SettingsConflict => new TwMessagePutSettings(clientChangeset, serverConfig, null, true),
                _ => TwMessagePutSettings.CreateRequest(clientChangeset, serverConfig)
            };
        }

    }

    private static FirewallLogEntry CreateBlockedOutboundEntry()
    {
        return new FirewallLogEntry
        {
            Timestamp = DateTime.UtcNow,
            Event = EventLogEvent.BLOCKED,
            AppPath = @"C:\Program Files\App\app.exe",
            Protocol = Protocol.TCP,
            Direction = RuleDirection.Out,
            RemoteIp = "203.0.113.8",
            RemotePort = 443
        };
    }
}

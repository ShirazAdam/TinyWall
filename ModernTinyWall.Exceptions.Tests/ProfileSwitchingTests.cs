using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModernTinyWall.Models;
using ModernTinyWall.Services;
using ModernTinyWall.TinyWall;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using static ModernTinyWall.Exceptions.Tests.NetworkProfilesTests;

namespace ModernTinyWall.Exceptions.Tests;

[TestClass]
public sealed class ProfileSwitchingTests
{
    private static readonly DateTime Now = new(2030, 1, 15, 12, 0, 0);
    private static readonly DateTime Boot = Now.AddHours(-2);
    private static readonly ObservedAdapter Wifi = new("{1}", "Wi-Fi", "Intel Wireless", "Wireless80211");
    private string _directory = string.Empty;

    [TestInitialize]
    public void Initialise() => _directory = Path.Combine(Path.GetTempPath(), "tw-profile-tests", Guid.NewGuid().ToString("N"));

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, true);
    }

    private static FirewallExceptionV3 Allow(string path, AppExceptionTimer timer = AppExceptionTimer.Permanent, DateTime? created = null) =>
        new(new ExecutableSubject(path), new UnrestrictedPolicy()) { Timer = timer, CreationDate = created ?? Now };

    private static FirewallExceptionV3 Block(string path) => new(new ExecutableSubject(path), HardBlockPolicy.Instance);

    /// <summary>"Home" (active) allows a.exe and b.exe; "Public" allows only a.exe.</summary>
    private static ServerConfiguration HomeAndPublic()
    {
        var config = new ServerConfiguration { ActiveProfileName = "Home" };
        config.ActiveProfile.AppExceptions.AddRange([Allow(@"C:\a.exe"), Allow(@"C:\b.exe")]);
        config.ActiveProfile.AllowLocalSubnet = true;
        var publicProfile = new ServerProfileConfiguration("Public");
        publicProfile.AppExceptions.Add(Allow(@"C:\a.exe"));
        config.Profiles.Add(publicProfile);
        return config;
    }

    private static ProfileSwitchPlan Plan(ServerConfiguration config, string target, FirewallMode mode = FirewallMode.Normal) =>
        ProfileSwitchPlanner.Plan(config, new ServerState { Mode = mode }, target, Now, Boot);

    private NetworkProfilesService Service(FakeSettingsClient client, WindowsNetworkCategory category = WindowsNetworkCategory.Public, bool vpn = false) =>
        new(client, () => new WindowsNetworkSnapshot([new ObservedNetwork("Network", category, true,
                vpn ? [new ObservedAdapter("{9}", "Corp", "WireGuard Tunnel", "Unknown")] : [Wifi])], [], null),
            new ProfileChangeHistory(Path.Combine(_directory, "history.json")), () => Now, () => Boot);

    #region Planning

    [TestMethod]
    public void SwitchingToASubsetNarrowsAccess()
    {
        var plan = Plan(HomeAndPublic(), "public");

        Assert.IsTrue(plan.IsAllowed);
        Assert.IsFalse(plan.Widens);
        Assert.AreEqual("Public", plan.ToProfile);
        Assert.IsTrue(plan.Items.Any(item => item.Effect == ProfileChangeEffect.Narrows && item.Description.Contains("b.exe")));
        Assert.IsTrue(plan.Items.Any(item => item.Effect == ProfileChangeEffect.Narrows && item.Description.Contains("local subnet")));
    }

    [TestMethod]
    public void AddedAllowancesLocalSubnetAndSpecialProfilesWiden()
    {
        var config = HomeAndPublic();
        config.ActiveProfileName = "Public";
        config.ActiveProfile.SpecialExceptions.Add("File_Sharing");
        config.ActiveProfileName = "Home";
        config.ActiveProfile.SpecialExceptions.Add("Remote_Desktop");

        var plan = Plan(config, "Public");
        var back = Plan(SwitchedTo(config, "Public"), "Home");

        Assert.IsTrue(plan.Items.Any(item => item.Effect == ProfileChangeEffect.Widens && item.Description.Contains("File Sharing")));
        Assert.IsTrue(back.Widens);
        Assert.IsTrue(back.Items.Any(item => item.Effect == ProfileChangeEffect.Widens && item.Description.Contains("b.exe")));
        Assert.IsTrue(back.Items.Any(item => item.Effect == ProfileChangeEffect.Widens && item.Description.Contains("local subnet")));
        StringAssert.Contains(back.Describe(), "WIDEN");
    }

    [TestMethod]
    public async Task EnablingDisplayOffBlockingRequiresReviewEvenForASubsetOfRules()
    {
        var config = new ServerConfiguration { ActiveProfileName = "Current" };
        var subject = new ExecutableSubject(@"C:\restricted.exe");
        var rule = new FirewallExceptionV3(subject, new RuleListPolicy
        {
            Rules = [new RuleDef(Guid.Empty, "Restricted", subject, RuleAction.Allow, RuleDirection.Out, Protocol.TCP, 0)
                { RemoteAddresses = "192.0.2.1", RemotePorts = "443" }]
        });
        config.ActiveProfile.AppExceptions.Add(rule);
        config.ActiveProfile.AppExceptions.Add(Allow(@"C:\removed.exe"));
        var target = new ServerProfileConfiguration("Target") { DisplayOffBlock = true };
        target.AppExceptions.Add(rule);
        config.Profiles.Add(target);
        var (monitor, client) = await Monitor(true, new() { ["Public"] = "Target" }, config);
        var service = Service(client);
        var preview = (await service.PreviewSwitchAsync("Target")).Preview!;

        Assert.IsTrue(preview.Plan.Widens);
        StringAssert.Contains(preview.Plan.Describe(), "remote addresses");
        Assert.AreEqual("Review network profile", (await monitor.EvaluateAsync())?.Title);
        Assert.IsFalse((await service.ApplySwitchAsync(preview, false)).Success);
        Assert.AreEqual(0, client.Writes);
        Assert.IsTrue((await service.ApplySwitchAsync(preview, true)).Success);
    }

    [TestMethod]
    public void DisplayOffBlockingRequiresReviewEvenWhenBothProfilesEnableIt()
    {
        var config = HomeAndPublic();
        config.ActiveProfile.DisplayOffBlock = true;
        config.Profiles.Single(profile => profile.ProfileName == "Public").DisplayOffBlock = true;

        Assert.IsTrue(Plan(config, "Public").Widens);
        StringAssert.Contains(Plan(config, "Public").Describe(), "live inherited rules");
        config.ActiveProfileName = "Public";
        config.Profiles.Single(profile => profile.ProfileName == "Home").DisplayOffBlock = false;
        Assert.IsTrue(Plan(config, "Home").Widens);
    }

    [TestMethod]
    public void IdenticalInheritedRulesStillRequireReviewWhenDisplayOffBlockingIsEnabled()
    {
        var config = new ServerConfiguration { ActiveProfileName = "Current" };
        config.ActiveProfile.DisplayOffBlock = true;
        var inherited = Allow(@"C:\parent.exe");
        inherited.ChildProcessesInherit = true;
        config.ActiveProfile.AppExceptions.Add(inherited);
        var target = new ServerProfileConfiguration("Target") { DisplayOffBlock = true };
        target.AppExceptions.Add(inherited);
        config.Profiles.Add(target);

        Assert.IsTrue(Plan(config, "Target").Widens);
        StringAssert.Contains(Plan(config, "Target").Describe(), "live inherited rules");
    }

    [TestMethod]
    public void RemovingAHardBlockWidensAndAddingOneNarrows()
    {
        var config = new ServerConfiguration { ActiveProfileName = "Strict" };
        config.ActiveProfile.AppExceptions.Add(Block(@"C:\bad.exe"));
        config.Profiles.Add(new ServerProfileConfiguration("Empty"));

        var removing = Plan(config, "Empty");
        var adding = Plan(SwitchedTo(config, "Empty"), "Strict");

        Assert.IsTrue(removing.Widens);
        Assert.IsFalse(adding.Widens);
        Assert.IsTrue(adding.Items.Any(item => item.Effect == ProfileChangeEffect.Narrows && item.Description.Contains("bad.exe")));
    }

    [TestMethod]
    public void APermanentRuleThatIsOnlyTemporaryNowWidens()
    {
        var config = new ServerConfiguration { ActiveProfileName = "Now" };
        config.ActiveProfile.AppExceptions.Add(Allow(@"C:\a.exe", AppExceptionTimer.FOR_1_HOUR, Now.AddMinutes(-5)));
        var target = new ServerProfileConfiguration("Later");
        target.AppExceptions.Add(Allow(@"C:\a.exe"));
        config.Profiles.Add(target);

        var plan = Plan(config, "Later");

        Assert.IsTrue(plan.Widens);
        Assert.IsTrue(plan.Items.Any(item => item.Description.StartsWith("Keeps permanently")));
    }

    [TestMethod]
    public void DifferentTemporaryExpiriesRequireReviewForAllowAndBlockRules()
    {
        var config = new ServerConfiguration { ActiveProfileName = "Current" };
        config.ActiveProfile.AppExceptions.Add(Allow(@"C:\allow.exe", AppExceptionTimer.FOR_5_MINUTES));
        config.ActiveProfile.AppExceptions.Add(new FirewallExceptionV3(new ExecutableSubject(@"C:\block.exe"), HardBlockPolicy.Instance)
        {
            Timer = AppExceptionTimer.FOR_1_HOUR,
            CreationDate = Now
        });
        var target = new ServerProfileConfiguration("Target");
        target.AppExceptions.Add(Allow(@"C:\allow.exe", AppExceptionTimer.FOR_1_HOUR));
        target.AppExceptions.Add(new FirewallExceptionV3(new ExecutableSubject(@"C:\block.exe"), HardBlockPolicy.Instance)
        {
            Timer = AppExceptionTimer.FOR_5_MINUTES,
            CreationDate = Now
        });
        config.Profiles.Add(target);

        var plan = Plan(config, "Target");

        Assert.IsTrue(plan.Widens);
        Assert.IsTrue(plan.Items.Any(item => item.Description.Contains("Temporary rules or their expiry differ")));
    }

    [TestMethod]
    public void UnchangedTemporaryRulesDoNotRequireReviewJustBecauseTheyAreTemporary()
    {
        var config = new ServerConfiguration { ActiveProfileName = "Current" };
        config.ActiveProfile.AppExceptions.Add(Allow(@"C:\allow.exe", AppExceptionTimer.FOR_1_HOUR));
        var target = new ServerProfileConfiguration("Target");
        target.AppExceptions.Add(config.ActiveProfile.AppExceptions[0]);
        config.Profiles.Add(target);

        Assert.IsFalse(Plan(config, "Target").Widens);
    }

    [TestMethod]
    public void SameTemporaryTimerWithDifferentCreationTimesRequiresReview()
    {
        var config = new ServerConfiguration { ActiveProfileName = "Current" };
        var current = Allow(@"C:\allow.exe", AppExceptionTimer.FOR_1_HOUR, Now.AddMinutes(-30));
        config.ActiveProfile.AppExceptions.Add(current);
        var target = new ServerProfileConfiguration("Target");
        target.AppExceptions.Add(Allow(@"C:\allow.exe", AppExceptionTimer.FOR_1_HOUR, Now));
        config.Profiles.Add(target);

        Assert.IsTrue(Plan(config, "Target").Widens);
    }

    [TestMethod]
    public void RemovingAnExplicitChildRuleRequiresReviewWhenAParentRuleInherits()
    {
        var config = new ServerConfiguration { ActiveProfileName = "Current" };
        var parent = Allow(@"C:\parent.exe");
        parent.ChildProcessesInherit = true;
        config.ActiveProfile.AppExceptions.Add(parent);
        config.ActiveProfile.AppExceptions.Add(new FirewallExceptionV3(new ExecutableSubject(@"C:\child.exe"), new TcpUdpPolicy()));
        var target = new ServerProfileConfiguration("Target");
        target.AppExceptions.Add(parent);
        config.Profiles.Add(target);

        var plan = Plan(config, "Target");

        Assert.IsTrue(plan.Widens);
        Assert.IsTrue(plan.Items.Any(item => item.Description.Contains("inheritance")));
    }

    [TestMethod]
    public void ChangesWithUnknownSpecialProfileContentsRequireReview()
    {
        var config = new ServerConfiguration { ActiveProfileName = "Current" };
        config.ActiveProfile.SpecialExceptions.Add("Example");
        config.ActiveProfile.AppExceptions.Add(Allow(@"C:\child.exe"));
        var target = new ServerProfileConfiguration("Target");
        target.SpecialExceptions.Add("Example");
        config.Profiles.Add(target);

        Assert.IsTrue(Plan(config, "Target").Widens);
        target.AppExceptions.Add(config.ActiveProfile.AppExceptions[0]);
        Assert.IsFalse(Plan(config, "Target").Widens);
        target.SpecialExceptions.Clear();
        Assert.IsTrue(Plan(config, "Target").Widens);
    }

    [TestMethod]
    public void StaleTemporaryRulesInTheTargetAreDroppedAndNeverCountedAsAllowed()
    {
        var config = HomeAndPublic();
        var target = config.Profiles.Single(profile => profile.ProfileName == "Public");
        target.AppExceptions.Add(Allow(@"C:\expired.exe", AppExceptionTimer.FOR_5_MINUTES, Now.AddMinutes(-10)));
        target.AppExceptions.Add(Allow(@"C:\before-restart.exe", AppExceptionTimer.UNTIL_REBOOT, Boot.AddMinutes(-1)));
        target.AppExceptions.Add(Allow(@"C:\since-restart.exe", AppExceptionTimer.UNTIL_REBOOT, Boot.AddMinutes(1)));
        target.AppExceptions.Add(Allow(@"C:\current.exe", AppExceptionTimer.FOR_1_HOUR, Now.AddMinutes(-10)));

        var plan = Plan(config, "Public");
        ProfileSwitchPlanner.Apply(config, "Public", Now, Boot);

        Assert.HasCount(2, plan.DroppedTemporaryRules);
        Assert.IsTrue(plan.Items.Any(item => item.Effect == ProfileChangeEffect.Widens && item.Description.Contains("since-restart.exe")));
        Assert.IsFalse(plan.Items.Any(item => item.Description.Contains("expired.exe") || item.Description.Contains("before-restart.exe")));
        Assert.AreEqual("Public", config.ActiveProfileName);
        CollectionAssert.AreEquivalent(new[] { @"C:\a.exe", @"C:\since-restart.exe", @"C:\current.exe" },
            config.ActiveProfile.AppExceptions.Select(rule => ((ExecutableSubject)rule.Subject).ExecutablePath).ToArray());
    }

    [TestMethod]
    public void UnsafeSwitchesAreRefused()
    {
        var config = HomeAndPublic();
        var duplicate = HomeAndPublic();
        duplicate.Profiles.Add(new ServerProfileConfiguration("PUBLIC"));

        Assert.IsNotNull(Plan(config, "Home").Refusal);
        Assert.IsNotNull(Plan(config, "Work").Refusal);
        Assert.IsNotNull(Plan(duplicate, "Public").Refusal);
        StringAssert.Contains(Plan(config, "Public", FirewallMode.Learning).Refusal, "auto-learn");
    }

    [TestMethod]
    public void CopiedProfilesTakeOnlyPermanentRulesWithNewIdentifiers()
    {
        var config = HomeAndPublic();
        config.ActiveProfile.AppExceptions.Add(Allow(@"C:\temp.exe", AppExceptionTimer.FOR_1_HOUR));

        var copy = ProfileSwitchPlanner.CreateProfile(config, " Work ", copyActive: true);
        var empty = ProfileSwitchPlanner.CreateProfile(config, "Café", copyActive: false);

        Assert.AreEqual("Work", copy.ProfileName);
        Assert.HasCount(2, copy.AppExceptions);
        Assert.IsTrue(copy.AllowLocalSubnet);
        Assert.IsFalse(copy.AppExceptions.Select(rule => rule.Id).Intersect(config.ActiveProfile.AppExceptions.Select(rule => rule.Id)).Any());
        Assert.IsEmpty(empty.AppExceptions);
        Assert.IsFalse(empty.AllowLocalSubnet);
        Assert.IsNotNull(ProfileSwitchPlanner.ValidateNewName(config, "public"));
        Assert.IsNotNull(ProfileSwitchPlanner.ValidateNewName(config, " "));
        Assert.IsNull(ProfileSwitchPlanner.ValidateNewName(config, "Work"));
    }

    private static ServerConfiguration SwitchedTo(ServerConfiguration config, string profile)
    {
        var copy = FakeSettingsClient.Copy(config);
        copy.ActiveProfileName = profile;
        return copy;
    }

    #endregion

    #region Guarded apply and undo

    [TestMethod]
    public async Task ANarrowingSwitchIsAppliedRecordedAndUndoable()
    {
        var client = new FakeSettingsClient { Config = HomeAndPublic() };
        var service = Service(client);

        var preview = (await service.PreviewSwitchAsync("Public")).Preview!;
        var result = await service.ApplySwitchAsync(preview, wideningConfirmed: false);

        Assert.IsTrue(result.Success, result.Message);
        Assert.AreEqual("Public", client.Config.ActiveProfileName);
        var record = (await service.GetHistoryAsync()).Single();
        Assert.IsTrue(record.IsApplied);

        var undo = await service.PreviewUndoAsync(record.Id);
        Assert.IsTrue(undo.IsAllowed, undo.Refusal);
        Assert.IsTrue(undo.Widens);
        Assert.IsFalse((await service.UndoAsync(record.Id, undo.Text, wideningConfirmed: false)).Success);
        Assert.AreEqual("Public", client.Config.ActiveProfileName);
        var undone = await service.UndoAsync(record.Id, undo.Text, wideningConfirmed: true);

        Assert.IsTrue(undone.Success, undone.Message);
        Assert.AreEqual("Home", client.Config.ActiveProfileName);
        Assert.AreEqual(ProfileChangeHistory.Undone, (await service.GetHistoryAsync()).Single().Status);
    }

    [TestMethod]
    public async Task AWideningSwitchNeedsExplicitConfirmation()
    {
        var config = HomeAndPublic();
        config.ActiveProfileName = "Public";
        var client = new FakeSettingsClient { Config = config };
        var service = Service(client);

        var preview = (await service.PreviewSwitchAsync("Home")).Preview!;
        var refused = await service.ApplySwitchAsync(preview, wideningConfirmed: false);
        var confirmed = await service.ApplySwitchAsync(preview, wideningConfirmed: true);

        Assert.IsTrue(preview.Plan.Widens);
        Assert.IsFalse(refused.Success);
        Assert.IsTrue(confirmed.Success, confirmed.Message);
        Assert.AreEqual(1, client.Writes);
        Assert.AreEqual("Home", client.Config.ActiveProfileName);
    }

    [TestMethod]
    public async Task StalePreviewsAndConflictingWritesChangeNothing()
    {
        var client = new FakeSettingsClient { Config = HomeAndPublic() };
        var service = Service(client);

        var preview = (await service.PreviewSwitchAsync("Public")).Preview!;
        client.ChangeElsewhere(config => config.ActiveProfile.AppExceptions.Add(Allow(@"C:\new.exe")));
        var stale = await service.ApplySwitchAsync(preview, false);

        var fresh = (await service.PreviewSwitchAsync("Public")).Preview!;
        client.BeforeWrite = () => client.ChangeElsewhere(config => config.LockHostsFile = !config.LockHostsFile);
        var conflict = await service.ApplySwitchAsync(fresh, false);

        Assert.IsFalse(stale.Success);
        Assert.IsTrue(stale.NeedsReview);
        Assert.IsFalse(conflict.Success);
        Assert.AreEqual("Home", client.Config.ActiveProfileName);
        Assert.AreEqual(ProfileChangeHistory.NotApplied, (await service.GetHistoryAsync()).Single().Status);
    }

    [TestMethod]
    public async Task UnavailableAndLockedServicesAreReportedWithoutClaimingSuccess()
    {
        var client = new FakeSettingsClient { Config = HomeAndPublic() };
        var service = Service(client);
        var preview = (await service.PreviewSwitchAsync("Public")).Preview!;

        client.Locked = true;
        var locked = await service.ApplySwitchAsync(preview, false);
        client.Locked = false;
        client.Unavailable = true;
        var unavailable = await service.ApplySwitchAsync(preview, false);
        var created = await service.CreateProfileAsync("Work", false);

        Assert.IsFalse(locked.Success);
        StringAssert.Contains(locked.Message, "locked");
        Assert.IsFalse(unavailable.Success);
        Assert.IsFalse(created.Success);
        Assert.AreEqual("Home", client.Config.ActiveProfileName);
    }

    [TestMethod]
    public async Task UndoIsRefusedAfterAnyLaterChange()
    {
        var client = new FakeSettingsClient { Config = HomeAndPublic() };
        var service = Service(client);
        var created = await service.CreateProfileAsync("Work", copyActive: true);
        var record = (await service.GetHistoryAsync()).Single();

        client.ChangeElsewhere(config => config.AutoUpdateCheck = !config.AutoUpdateCheck);
        var undo = await service.PreviewUndoAsync(record.Id);

        Assert.IsTrue(created.Success, created.Message);
        Assert.IsFalse(undo.IsAllowed);
        Assert.HasCount(3, client.Config.Profiles);
    }

    [TestMethod]
    public async Task TheActiveProfileCannotBeDeletedButAStoredOneCanBeAndRestored()
    {
        var client = new FakeSettingsClient { Config = HomeAndPublic() };
        var service = Service(client);

        var active = await service.DeleteProfileAsync("home");
        var stored = await service.DeleteProfileAsync("Public");
        var record = (await service.GetHistoryAsync()).First();
        var undo = await service.PreviewUndoAsync(record.Id);
        var restored = await service.UndoAsync(record.Id, undo.Text, undo.Widens);

        Assert.IsFalse(active.Success);
        Assert.IsTrue(stored.Success, stored.Message);
        Assert.IsFalse(undo.Widens);
        StringAssert.Contains(undo.Text, "Restores stored profile \"Public\"");
        Assert.IsTrue(restored.Success, restored.Message);
        Assert.HasCount(2, client.Config.Profiles);
    }

    #endregion

    #region Automatic switching

    private async Task<(NetworkProfileMonitor Monitor, FakeSettingsClient Client)> Monitor(
        bool enabled, Dictionary<string, string> mappings, ServerConfiguration config, bool vpn = false,
        WindowsNetworkCategory category = WindowsNetworkCategory.Public)
    {
        var options = new OptionsService(Path.Combine(_directory, "options.json"));
        await options.UpdateAsync(current => current with { NetworkProfileAutoSwitch = enabled, NetworkProfileMappings = mappings });
        var client = new FakeSettingsClient { Config = config };
        return (new NetworkProfileMonitor(Service(client, category, vpn), options), client);
    }

    [TestMethod]
    public void TheDeciderOnlyConsidersOneKnownNonVpnNetwork()
    {
        var mappings = new Dictionary<string, string> { ["Public"] = "Public" };
        var single = new NetworkContext(NetworkContextKind.Single, WindowsNetworkCategory.Public, "one");
        var vpn = new NetworkContext(NetworkContextKind.Vpn, null, "vpn");

        Assert.AreEqual(AutoSwitchAction.None, AutoSwitchDecider.Decide(false, mappings, single, "Home").Action);
        Assert.AreEqual(AutoSwitchAction.Consider, AutoSwitchDecider.Decide(true, mappings, single, "Home").Action);
        Assert.AreEqual(AutoSwitchAction.None, AutoSwitchDecider.Decide(true, mappings, single, "public").Action);
        Assert.AreEqual(AutoSwitchAction.None, AutoSwitchDecider.Decide(true, new Dictionary<string, string>(), single, "Home").Action);
        Assert.AreEqual(AutoSwitchAction.Stay, AutoSwitchDecider.Decide(true, mappings, vpn, "Home").Action);
    }

    [TestMethod]
    public async Task AutomaticSwitchingIsOffByDefaultAndChangesNothing()
    {
        var (monitor, client) = await Monitor(false, new() { ["Public"] = "Public" }, HomeAndPublic());

        Assert.IsNull(await monitor.EvaluateAsync());
        Assert.AreEqual(0, client.Writes);
        Assert.IsFalse(new ModernTinyWallOptions().NetworkProfileAutoSwitch);
    }

    [TestMethod]
    public async Task AutomaticSwitchingAppliesOnlyNarrowingSwitches()
    {
        var (monitor, client) = await Monitor(true, new() { ["Public"] = "Public" }, HomeAndPublic());

        var notification = await monitor.EvaluateAsync();

        Assert.AreEqual("Public", client.Config.ActiveProfileName);
        Assert.AreEqual("Network profile switched", notification?.Title);
        Assert.IsNull(await monitor.EvaluateAsync());
        Assert.AreEqual(1, client.Writes);
    }

    [TestMethod]
    public async Task UndoWithDifferentTemporaryRulesAlsoNeedsConfirmation()
    {
        var config = new ServerConfiguration { ActiveProfileName = "Current" };
        config.ActiveProfile.AppExceptions.Add(Allow(@"C:\app.exe", AppExceptionTimer.FOR_5_MINUTES));
        var target = new ServerProfileConfiguration("Target");
        target.AppExceptions.Add(Allow(@"C:\app.exe", AppExceptionTimer.FOR_1_HOUR));
        config.Profiles.Add(target);
        var client = new FakeSettingsClient { Config = config };
        var service = Service(client);
        var switchPreview = (await service.PreviewSwitchAsync("Target")).Preview!;
        var switched = await service.ApplySwitchAsync(switchPreview, wideningConfirmed: true);
        var record = (await service.GetHistoryAsync()).Single();
        var undo = await service.PreviewUndoAsync(record.Id);

        var refused = await service.UndoAsync(record.Id, undo.Text, wideningConfirmed: false);

        Assert.IsTrue(switched.Success);
        Assert.IsTrue(undo.Widens);
        Assert.IsFalse(refused.Success);
        Assert.AreEqual("Target", client.Config.ActiveProfileName);
    }

    [TestMethod]
    public async Task AutomaticSwitchingOnlySuggestsWideningSwitches()
    {
        var config = HomeAndPublic();
        config.ActiveProfileName = "Public";
        var (monitor, client) = await Monitor(true, new() { ["Private"] = "Home" }, config, category: WindowsNetworkCategory.Private);

        var notification = await monitor.EvaluateAsync();

        Assert.AreEqual("Review network profile", notification?.Title);
        Assert.AreEqual(0, client.Writes);
        Assert.AreEqual("Public", client.Config.ActiveProfileName);
        Assert.IsNull(await monitor.EvaluateAsync());
    }

    [TestMethod]
    public async Task AutomaticSwitchAndUnconfirmedApplyRefuseUncertainTemporaryRules()
    {
        var config = new ServerConfiguration { ActiveProfileName = "Current" };
        config.ActiveProfile.AppExceptions.Add(Allow(@"C:\app.exe", AppExceptionTimer.FOR_5_MINUTES));
        var target = new ServerProfileConfiguration("Target");
        target.AppExceptions.Add(Allow(@"C:\app.exe", AppExceptionTimer.FOR_1_HOUR));
        config.Profiles.Add(target);
        var (monitor, client) = await Monitor(true, new() { ["Public"] = "Target" }, config);
        var service = Service(client);
        var preview = (await service.PreviewSwitchAsync("Target")).Preview!;

        var notification = await monitor.EvaluateAsync();
        var result = await service.ApplySwitchAsync(preview, wideningConfirmed: false);

        Assert.AreEqual("Review network profile", notification?.Title);
        Assert.IsFalse(result.Success);
        Assert.AreEqual(0, client.Writes);
        Assert.AreEqual("Current", client.Config.ActiveProfileName);
    }

    [TestMethod]
    public async Task AutomaticSwitchRefusesPotentialInheritedRuleExposure()
    {
        var config = new ServerConfiguration { ActiveProfileName = "Current" };
        var parent = Allow(@"C:\parent.exe");
        parent.ChildProcessesInherit = true;
        config.ActiveProfile.AppExceptions.Add(parent);
        config.ActiveProfile.AppExceptions.Add(new FirewallExceptionV3(new ExecutableSubject(@"C:\child.exe"), new TcpUdpPolicy()));
        var target = new ServerProfileConfiguration("Target");
        target.AppExceptions.Add(parent);
        config.Profiles.Add(target);
        var (monitor, client) = await Monitor(true, new() { ["Public"] = "Target" }, config);

        var notification = await monitor.EvaluateAsync();

        Assert.AreEqual("Review network profile", notification?.Title);
        Assert.AreEqual(0, client.Writes);
        Assert.AreEqual("Current", client.Config.ActiveProfileName);
    }

    [TestMethod]
    public async Task AutomaticSwitchingStaysOnTheCurrentProfileWithAVpn()
    {
        var (monitor, client) = await Monitor(true, new() { ["Public"] = "Public" }, HomeAndPublic(), vpn: true);

        var notification = await monitor.EvaluateAsync();

        Assert.AreEqual("Network profile unchanged", notification?.Title);
        Assert.AreEqual(0, client.Writes);
        Assert.IsNull(await monitor.EvaluateAsync());
    }

    [TestMethod]
    public void ScheduleBoundariesIncludeStartAndExcludeEndIncludingOvernight()
    {
        var day = new ProfileSchedule { Target = "Public", StartMinute = 9 * 60, EndMinute = 17 * 60 };
        Assert.IsFalse(day.Contains(Now.Date.AddHours(8).AddMinutes(59)));
        Assert.IsTrue(day.Contains(Now.Date.AddHours(9)));
        Assert.IsTrue(day.Contains(Now.Date.AddHours(16).AddMinutes(59)));
        Assert.IsFalse(day.Contains(Now.Date.AddHours(17)));
        var night = day with { StartMinute = 22 * 60, EndMinute = 6 * 60 };
        Assert.IsTrue(night.Contains(Now.Date.AddHours(22)));
        Assert.IsTrue(night.Contains(Now.Date.AddDays(1).AddHours(5).AddMinutes(59)));
        Assert.IsFalse(night.Contains(Now.Date.AddHours(6)));
        Assert.IsNotNull((day with { EndMinute = day.StartMinute }).Validate());
        Assert.IsNotNull((day with { StartMinute = -1 }).Validate());
    }

    [TestMethod]
    public void SchedulePausesForAmbiguousAndInvalidLocalTimes()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("GMT Standard Time");
        var schedule = new ProfileSchedule { Enabled = true, Target = "Public", StartMinute = 0, EndMinute = 180 };
        var network = new NetworkContext(NetworkContextKind.Single, WindowsNetworkCategory.Public, "one");

        Assert.AreEqual(AutoSwitchAction.Stay, NetworkProfileMonitor.ScheduleDecision(
            schedule, network, "Home", new DateTime(2030, 10, 27, 1, 30, 0), zone).Action);
        Assert.AreEqual(AutoSwitchAction.Stay, NetworkProfileMonitor.ScheduleDecision(
            schedule, network, "Home", new DateTime(2030, 3, 31, 1, 30, 0), zone).Action);
    }

    [TestMethod]
    public async Task ScheduledSwitchUsesGuardedPreviewAndDoesNotRestoreAtEnd()
    {
        var clock = Now;
        var options = new OptionsService(Path.Combine(_directory, "schedule.json"));
        await options.UpdateAsync(current => current with
        {
            ProfileSchedule = new ProfileSchedule { Enabled = true, Target = "Public", StartMinute = 9 * 60, EndMinute = 17 * 60 }
        });
        var client = new FakeSettingsClient { Config = HomeAndPublic() };
        using var monitor = new NetworkProfileMonitor(Service(client), options, () => clock);

        Assert.AreEqual("Network profile switched", (await monitor.EvaluateAsync())?.Title);
        Assert.AreEqual("Public", client.Config.ActiveProfileName);
        clock = clock.Date.AddHours(17);
        Assert.IsNull(await monitor.EvaluateAsync());
        Assert.AreEqual(1, client.Writes);
    }

    [TestMethod]
    public async Task ScheduleDoesNotApplyWideningDisplayOffOrConflictingSettings()
    {
        var config = HomeAndPublic();
        config.Profiles.Single(profile => profile.ProfileName == "Public").DisplayOffBlock = true;
        var options = new OptionsService(Path.Combine(_directory, "schedule.json"));
        await options.UpdateAsync(current => current with
        {
            ProfileSchedule = new ProfileSchedule { Enabled = true, Target = "Public" }
        });
        var client = new FakeSettingsClient { Config = config };
        using var monitor = new NetworkProfileMonitor(Service(client), options, () => Now);

        Assert.AreEqual("Review network profile", (await monitor.EvaluateAsync())?.Title);
        await options.UpdateAsync(current => current with { NetworkProfileAutoSwitch = true });
        Assert.AreEqual("Automatic profile switching paused", (await monitor.EvaluateAsync())?.Title);
        Assert.AreEqual(0, client.Writes);
    }

    [TestMethod]
    public async Task ScheduleStopsIfNetworkOrTimeChangesBeforeApply()
    {
        var options = new OptionsService(Path.Combine(_directory, "schedule.json"));
        await options.UpdateAsync(current => current with
        {
            ProfileSchedule = new ProfileSchedule { Enabled = true, Target = "Public" }
        });
        var client = new FakeSettingsClient { Config = HomeAndPublic() };
        var reads = 0;
        WindowsNetworkSnapshot Networks() => new([new ObservedNetwork(++reads == 1 ? "First" : "Changed",
            WindowsNetworkCategory.Public, true, [Wifi])], [], null);
        var service = new NetworkProfilesService(client, Networks, new ProfileChangeHistory(Path.Combine(_directory, "history.json")), () => Now, () => Boot);
        using var networkMonitor = new NetworkProfileMonitor(service, options, () => Now);
        Assert.AreEqual("Network profile unchanged", (await networkMonitor.EvaluateAsync())?.Title);
        Assert.AreEqual(0, client.Writes);

        var clockReads = 0;
        using var timeMonitor = new NetworkProfileMonitor(Service(client), options,
            () => ++clockReads == 1 ? Now : Now.Date.AddHours(17));
        Assert.AreEqual("Network profile unchanged", (await timeMonitor.EvaluateAsync())?.Title);
        Assert.AreEqual(0, client.Writes);
    }

    [TestMethod]
    public async Task ScheduleKeepsCurrentProfileForMissingTargetOrVpn()
    {
        var options = new OptionsService(Path.Combine(_directory, "schedule.json"));
        await options.UpdateAsync(current => current with
        {
            ProfileSchedule = new ProfileSchedule { Enabled = true, Target = "Missing" }
        });
        var client = new FakeSettingsClient { Config = HomeAndPublic() };
        using var missing = new NetworkProfileMonitor(Service(client), options, () => Now);
        Assert.AreEqual("Network profile unchanged", (await missing.EvaluateAsync())?.Title);
        using var vpn = new NetworkProfileMonitor(Service(client, vpn: true), options, () => Now);
        Assert.AreEqual("Network profile unchanged", (await vpn.EvaluateAsync())?.Title);
        Assert.AreEqual(0, client.Writes);
    }

    [TestMethod]
    public async Task ScheduleStopsIfOptionsChangeDuringTheCheck()
    {
        var schedule = new ProfileSchedule { Enabled = true, Target = "Public" };
        var options = new ChangingOptions(new ModernTinyWallOptions { ProfileSchedule = schedule },
            new ModernTinyWallOptions { ProfileSchedule = schedule with { Enabled = false } });
        var client = new FakeSettingsClient { Config = HomeAndPublic() };
        using var monitor = new NetworkProfileMonitor(Service(client), options, () => Now);

        Assert.AreEqual("Network profile unchanged", (await monitor.EvaluateAsync())?.Title);
        Assert.AreEqual(0, client.Writes);
    }

    [TestMethod]
    public async Task ScheduleRefusesAmbiguousTargetAndLockedService()
    {
        var config = HomeAndPublic();
        config.Profiles.Add(new ServerProfileConfiguration("public"));
        var options = new OptionsService(Path.Combine(_directory, "schedule.json"));
        await options.UpdateAsync(current => current with
        {
            ProfileSchedule = new ProfileSchedule { Enabled = true, Target = "Public" }
        });
        var client = new FakeSettingsClient { Config = config };
        using var monitor = new NetworkProfileMonitor(Service(client), options, () => Now);
        Assert.AreEqual("Network profile unchanged", (await monitor.EvaluateAsync())?.Title);
        Assert.AreEqual(0, client.Writes);

        client.Locked = true;
        using var lockedMonitor = new NetworkProfileMonitor(Service(client), options, () => Now);
        Assert.AreEqual("Network profile unchanged", (await lockedMonitor.EvaluateAsync())?.Title);
        Assert.AreEqual(0, client.Writes);
    }

    private sealed class ChangingOptions(ModernTinyWallOptions first, ModernTinyWallOptions second) : IOptionsService
    {
        private int _reads;
        public Task<ModernTinyWallOptions> LoadAsync() => Task.FromResult(++_reads == 1 ? first : second);
        public Task SaveAsync(ModernTinyWallOptions options) => throw new NotSupportedException();
        public Task UpdateAsync(Func<ModernTinyWallOptions, ModernTinyWallOptions> update) => throw new NotSupportedException();
    }

    #endregion
}

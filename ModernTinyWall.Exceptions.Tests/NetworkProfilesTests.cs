using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModernTinyWall.Models;
using ModernTinyWall.Services;
using ModernTinyWall.TinyWall;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace ModernTinyWall.Exceptions.Tests;

[TestClass]
public sealed class NetworkProfilesTests
{
    private static readonly ObservedAdapter Wifi = new("{1}", "Wi-Fi", "Intel Wireless", "Wireless80211");
    private static readonly ObservedAdapter Ethernet = new("{2}", "Ethernet", "Realtek PCIe", "Ethernet");
    private static readonly ObservedAdapter WireGuard = new("{3}", "Office", "WireGuard Tunnel", "Unknown");

    private static WindowsNetworkSnapshot Snapshot(params ObservedNetwork[] networks) => new(networks, [], null);

    private static ObservedNetwork Network(string name, WindowsNetworkCategory category, params ObservedAdapter[] adapters) =>
        new(name, category, true, adapters);

    #region Network context

    [TestMethod]
    public void OneKnownNetworkIsUnambiguous()
    {
        var context = NetworkContextAnalyser.Assess(Snapshot(Network("Home", WindowsNetworkCategory.Private, Wifi)));

        Assert.AreEqual(NetworkContextKind.Single, context.Kind);
        Assert.AreEqual(WindowsNetworkCategory.Private, context.Category);
        Assert.IsTrue(context.IsUnambiguous);
    }

    [TestMethod]
    public void MultipleNetworksAreAmbiguousEvenWithTheSameCategory()
    {
        var context = NetworkContextAnalyser.Assess(Snapshot(
            Network("Home", WindowsNetworkCategory.Private, Wifi), Network("Dock", WindowsNetworkCategory.Private, Ethernet)));

        Assert.AreEqual(NetworkContextKind.Multiple, context.Kind);
        Assert.IsFalse(context.IsUnambiguous);
    }

    [TestMethod]
    public void VpnAdaptersMakeTheContextAmbiguousWhetherOrNotWindowsAttachesThemToANetwork()
    {
        var attached = NetworkContextAnalyser.Assess(Snapshot(Network("Office", WindowsNetworkCategory.DomainAuthenticated, WireGuard)));
        var detached = NetworkContextAnalyser.Assess(new WindowsNetworkSnapshot(
            [Network("Café", WindowsNetworkCategory.Public, Wifi)], [new ObservedAdapter("{4}", "Corp", "Cisco AnyConnect", "Ethernet")], null));
        var tunnel = NetworkContextAnalyser.Assess(Snapshot(Network("Home", WindowsNetworkCategory.Private, new ObservedAdapter("{5}", "x", "y", "Tunnel"))));
        var virtualAdapter = NetworkContextAnalyser.Assess(Snapshot(Network("Mullvad", WindowsNetworkCategory.Private, new ObservedAdapter("{6}", "Mullvad", "Mullvad Tunnel", "53"))));

        Assert.AreEqual(NetworkContextKind.Vpn, attached.Kind);
        Assert.AreEqual(NetworkContextKind.Vpn, detached.Kind);
        Assert.AreEqual(NetworkContextKind.Vpn, tunnel.Kind);
        Assert.AreEqual(NetworkContextKind.Vpn, virtualAdapter.Kind);
        Assert.IsFalse(attached.IsUnambiguous || detached.IsUnambiguous || tunnel.IsUnambiguous);
    }

    [TestMethod]
    public void NoNetworkUnknownCategoryAndUnavailableAreNotUnambiguous()
    {
        var none = NetworkContextAnalyser.Assess(Snapshot());
        var unknown = NetworkContextAnalyser.Assess(Snapshot(Network("Mystery", WindowsNetworkCategory.Unknown, Wifi)));
        var failed = NetworkContextAnalyser.Assess(WindowsNetworkSnapshot.Failed("access denied"));

        Assert.AreEqual(NetworkContextKind.NoNetwork, none.Kind);
        Assert.AreEqual(NetworkContextKind.UnknownCategory, unknown.Kind);
        Assert.AreEqual(NetworkContextKind.Unavailable, failed.Kind);
        StringAssert.Contains(failed.Summary, "access denied");
        Assert.IsFalse(none.IsUnambiguous || unknown.IsUnambiguous || failed.IsUnambiguous);
    }

    [TestMethod]
    public void TheWindowsNetworkReaderReturnsASnapshotOnThisMachine()
    {
        var snapshot = WindowsNetworkReader.Read();

        if (snapshot.Unavailable is not null)
            Assert.Inconclusive(snapshot.Unavailable);
        Assert.IsTrue(snapshot.Networks.All(network => !string.IsNullOrEmpty(network.Name)));
    }

    #endregion

    #region Policy summary

    [TestMethod]
    public void PolicySummaryCountsRulesPerProfileAndMarksTheActiveOne()
    {
        var config = new ServerConfiguration { ActiveProfileName = "Home" };
        config.ActiveProfile.AllowLocalSubnet = true;
        config.ActiveProfile.SpecialExceptions.Add("File_Sharing");
        config.ActiveProfile.AppExceptions.Add(new FirewallExceptionV3(new ExecutableSubject(@"C:\a.exe"), new UnrestrictedPolicy()));
        config.ActiveProfile.AppExceptions.Add(new FirewallExceptionV3(new ExecutableSubject(@"C:\b.exe"), HardBlockPolicy.Instance)
            { Timer = AppExceptionTimer.FOR_5_MINUTES });
        config.Profiles.Add(new ServerProfileConfiguration("Public"));

        var summary = TinyWallPolicySummary.Build(config, new ServerState { Mode = FirewallMode.Normal });

        Assert.AreEqual("Home", summary.Active.Name);
        Assert.AreEqual(1, summary.Active.PermanentRules);
        Assert.AreEqual(1, summary.Active.TemporaryRules);
        Assert.AreEqual(1, summary.Active.HardBlocks);
        Assert.HasCount(2, summary.Profiles);
        Assert.IsFalse(summary.Profiles.Single(profile => profile.Name == "Public").IsActive);
        var notes = summary.CoverageNotes();
        Assert.IsTrue(notes.Any(note => note.Contains("does not use the Windows network category")));
        Assert.IsTrue(notes.Any(note => note.Contains("Allow local subnet is on")));
    }

    [TestMethod]
    public void AMissingActiveProfileIsShownAsEmptyWithoutChangingTheConfiguration()
    {
        var config = new ServerConfiguration { ActiveProfileName = "Default" };

        var summary = TinyWallPolicySummary.Build(config, null);

        Assert.AreEqual(0, summary.Active.PermanentRules);
        Assert.AreEqual(FirewallMode.Unknown, summary.Mode);
        Assert.IsEmpty(config.Profiles);
    }

    [TestMethod]
    public async Task OverviewReportsAnUnavailableServiceWithoutHidingTheNetworks()
    {
        var service = Service(new FakeSettingsClient { Unavailable = true },
            () => Snapshot(Network("Home", WindowsNetworkCategory.Private, Wifi)));

        var overview = await service.GetOverviewAsync();

        Assert.IsNull(overview.Policy);
        StringAssert.Contains(overview.PolicyUnavailable, "could not be contacted");
        Assert.AreEqual(NetworkContextKind.Single, overview.Context.Kind);
    }

    [TestMethod]
    public async Task OverviewTreatsANetworkReaderFailureAsUnavailable()
    {
        var service = Service(new FakeSettingsClient(), () => throw new InvalidOperationException("boom"));

        var overview = await service.GetOverviewAsync();

        Assert.AreEqual(NetworkContextKind.Unavailable, overview.Context.Kind);
        Assert.IsNotNull(overview.Policy);
    }

    #endregion

    internal static NetworkProfilesService Service(IServiceSettingsClient client, Func<WindowsNetworkSnapshot> networks, string? historyPath = null) =>
        new(client, networks, new ProfileChangeHistory(historyPath ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tw-profile-tests", Guid.NewGuid().ToString("N"), "history.json")),
            () => DateTime.Now, () => DateTime.Now.AddHours(-1));

    internal sealed class FakeSettingsClient : IServiceSettingsClient
    {
        public ServerConfiguration Config { get; set; } = new() { ActiveProfileName = "Default" };
        public ServerState State { get; } = new() { Mode = FirewallMode.Normal };
        public Guid Revision { get; private set; } = Guid.NewGuid();
        public bool Unavailable { get; set; }
        public bool Locked { get; set; }
        public int Writes { get; private set; }
        public Action? BeforeWrite { get; set; }

        public MessageType GetServerConfig(out ServerConfiguration? serverConfig, out ServerState? serverState, ref Guid clientChangeset)
        {
            serverConfig = null;
            serverState = null;
            if (Unavailable)
                return MessageType.COM_ERROR;
            serverConfig = Copy(Config);
            serverState = State;
            clientChangeset = Revision;
            return MessageType.GET_SETTINGS;
        }

        public TwMessage SetServerConfig(ServerConfiguration serverConfig, Guid clientChangeset)
        {
            Writes++;
            BeforeWrite?.Invoke();
            if (Unavailable)
                return TwMessageComError.Instance;
            if (Locked)
                return TwMessageLocked.Instance;
            if (clientChangeset != Revision)
                return new TwMessagePutSettings(Revision, Copy(Config), null, true);
            Config = Copy(serverConfig);
            Revision = Guid.NewGuid();
            return new TwMessagePutSettings(Revision, Copy(Config), null, false);
        }

        public void ChangeElsewhere(Action<ServerConfiguration> change)
        {
            change(Config);
            Revision = Guid.NewGuid();
        }

        public static ServerConfiguration Copy(ServerConfiguration config) =>
            SerialisationHelper.Deserialise(SerialisationHelper.Serialise(config), new ServerConfiguration());
    }
}

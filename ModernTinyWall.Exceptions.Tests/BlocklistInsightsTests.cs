using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModernTinyWall.Models;
using ModernTinyWall.TinyWall;
using System;

namespace ModernTinyWall.Exceptions.Tests;

[TestClass]
public sealed class BlocklistInsightsTests
{
    [TestMethod]
    public void ReportsSavedSettingsAndAdvertisedModulesWithoutClaimingInstallation()
    {
        var config = new ServerConfiguration();
        config.Blocklists.EnableBlocklists = true;
        config.Blocklists.EnableHostsBlocklist = true;
        config.Blocklists.EnablePortBlocklist = false;
        var state = StateWithModules("hostSfile", "Database");

        var result = BlocklistInsights.FromService(MessageType.GET_SETTINGS, config, state);

        StringAssert.Contains(result.Coverage, "blocklists on; hosts list on; malware port list off");
        StringAssert.Contains(result.Coverage, "not proof of installation");
        StringAssert.Contains(result.Coverage, "hosts list update entry reported; application database update entry reported");
    }

    [TestMethod]
    public void MasterSwitchGatesSavedListSelectionsAndMissingMetadataDoesNotMeanStale()
    {
        var config = new ServerConfiguration();
        config.Blocklists.EnableBlocklists = false;
        config.Blocklists.EnableHostsBlocklist = true;
        config.Blocklists.EnablePortBlocklist = true;

        var result = BlocklistInsights.FromService(MessageType.GET_SETTINGS, config, new ServerState());

        StringAssert.Contains(result.Coverage, "blocklists off; hosts list on, but gated by the master setting; malware port list on, but gated by the master setting");
        StringAssert.Contains(result.Coverage, "hosts list update information is unavailable");
    }

    [TestMethod]
    public void DuplicateUpdateEntriesAreAmbiguousWithoutSuppressingOtherModuleEvidence()
    {
        var result = BlocklistInsights.FromService(MessageType.GET_SETTINGS, new ServerConfiguration(),
            StateWithModules("HostsFile", "hostsfile", "Database"));

        StringAssert.Contains(result.Coverage, "hosts list update information is ambiguous; application database update entry reported");
    }

    [TestMethod]
    public void FailedLockedAndIncompleteRepliesNeverPresentSettingsAsVerified()
    {
        var config = new ServerConfiguration();
        config.Blocklists.EnableBlocklists = true;
        var state = StateWithModules("HostsFile");
        var failed = BlocklistInsights.FromService(MessageType.COM_ERROR, config, state);
        var locked = BlocklistInsights.FromService(MessageType.RESPONSE_LOCKED, config, state);
        var incomplete = BlocklistInsights.FromService(MessageType.GET_SETTINGS, null, state);

        foreach (var result in new[] { failed, locked, incomplete })
        {
            StringAssert.Contains(result.Coverage, "unavailable");
            Assert.IsFalse(result.Coverage.Contains("blocklists on", StringComparison.Ordinal));
            Assert.IsFalse(result.Coverage.Contains("update entry reported", StringComparison.Ordinal));
        }
        StringAssert.Contains(locked.Coverage, "locked");
    }

    private static ServerState StateWithModules(params string[] names) =>
        new() { Update = new() { Modules = Array.ConvertAll(names, name => new UpdateModule { Component = name }) } };
}

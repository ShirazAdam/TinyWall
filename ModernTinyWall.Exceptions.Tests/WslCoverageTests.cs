using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModernTinyWall.Models;
using ModernTinyWall.Services;
using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace ModernTinyWall.Exceptions.Tests;

[TestClass]
public sealed class WslCoverageTests
{
    private const string EnabledOutput = """
        {"Version":1,"Outcome":"Ok","Error":null,"FirewallService":"Running","WslCreator":true,"Setting":{"Enabled":"True","DefaultInboundAction":"Block","DefaultOutboundAction":"Allow","LoopbackEnabled":"True","AllowHostPolicyMerge":"True"},"Profiles":[{"Profile":"Public","Enabled":"True","DefaultInboundAction":"Block","DefaultOutboundAction":"Allow","AllowLocalFirewallRules":"True"}],"Rules":{"Total":16,"Enabled":15,"WslSpecific":10,"InboundAllow":6,"InboundBlock":4,"OutboundAllow":2,"OutboundBlock":3}}
        """;

    private static readonly WslPresence Installed = new(1, true, WslConfigSettings.Missing);

    private static WslCoverageSnapshot Snapshot(HyperVFirewallQuery query, WslPresence? wsl = null, int build = 26100) =>
        new(new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero), build, 1, wsl ?? Installed, query);

    [TestMethod]
    public void ParsesSuccessfulQuery()
    {
        var query = HyperVFirewallQuery.Parse("WARNING: ignored\r\n" + EnabledOutput);

        Assert.AreEqual(HyperVQueryOutcome.Ok, query.Outcome);
        Assert.IsTrue(query.WslCreatorRegistered);
        Assert.AreEqual("True", query.Setting?.Enabled);
        Assert.AreEqual(1, query.Profiles.Count);
        Assert.AreEqual(10, query.Rules?.WslSpecific);
        var assessment = WslCoverageAssessor.Assess(Snapshot(query));
        Assert.AreEqual(WslCoverageStatus.Enabled, assessment.Status);
        Assert.IsTrue(assessment.IsCertain);
    }

    [TestMethod]
    public void OnlyAnExplicitFalseIsReportedAsDisabled()
    {
        var disabled = HyperVFirewallQuery.Parse(EnabledOutput.Replace("\"Setting\":{\"Enabled\":\"True\"", "\"Setting\":{\"Enabled\":\"False\"", StringComparison.Ordinal));
        Assert.AreEqual(WslCoverageStatus.Disabled, WslCoverageAssessor.Assess(Snapshot(disabled)).Status);

        var notConfigured = HyperVFirewallQuery.Parse(EnabledOutput.Replace("\"Setting\":{\"Enabled\":\"True\"", "\"Setting\":{\"Enabled\":\"NotConfigured\"", StringComparison.Ordinal));
        var assessment = WslCoverageAssessor.Assess(Snapshot(notConfigured));
        Assert.AreEqual(WslCoverageStatus.NotConfigured, assessment.Status);
        Assert.IsFalse(assessment.IsCertain);
    }

    [TestMethod]
    [DataRow("""{"Version":1,"Outcome":"CmdletMissing","FirewallService":"Running"}""", (int)WslCoverageStatus.Unsupported)]
    [DataRow("""{"Version":1,"Outcome":"AccessDenied","Error":"Access denied","FirewallService":"Running"}""", (int)WslCoverageStatus.AccessDenied)]
    [DataRow("""{"Version":1,"Outcome":"Failed","Error":"Invalid class","FirewallService":"Running"}""", (int)WslCoverageStatus.QueryFailed)]
    [DataRow("""{"Version":2,"Outcome":"Ok"}""", (int)WslCoverageStatus.QueryFailed)]
    [DataRow("not json", (int)WslCoverageStatus.QueryFailed)]
    [DataRow("{broken", (int)WslCoverageStatus.QueryFailed)]
    [DataRow("", (int)WslCoverageStatus.QueryFailed)]
    public void FailedOrUnsupportedQueriesAreNeverReportedAsDisabled(string output, int expected)
    {
        var assessment = WslCoverageAssessor.Assess(Snapshot(HyperVFirewallQuery.Parse(output)));

        Assert.AreEqual((WslCoverageStatus)expected, assessment.Status);
        Assert.IsFalse(assessment.IsCertain);
        Assert.IsFalse(assessment.Summary.Contains("disabled", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void OlderBuildsExplainTheMinimumRequirement()
    {
        var assessment = WslCoverageAssessor.Assess(Snapshot(HyperVFirewallQuery.Unavailable(HyperVQueryOutcome.CmdletMissing, null), build: 19045));

        Assert.AreEqual(WslCoverageStatus.Unsupported, assessment.Status);
        StringAssert.Contains(assessment.Summary, "22621");
        StringAssert.Contains(assessment.Summary, "19045");
    }

    [TestMethod]
    public void TimeoutAndMissingPowerShellAreUncertain()
    {
        Assert.AreEqual(WslCoverageStatus.QueryFailed, WslCoverageAssessor.Assess(Snapshot(HyperVFirewallQuery.Unavailable(HyperVQueryOutcome.TimedOut, null))).Status);
        Assert.AreEqual(WslCoverageStatus.Unsupported, WslCoverageAssessor.Assess(Snapshot(HyperVFirewallQuery.Unavailable(HyperVQueryOutcome.PowerShellUnavailable, null))).Status);
    }

    [TestMethod]
    public void StoppedFirewallServiceMakesTheResultUncertain()
    {
        var query = HyperVFirewallQuery.Parse(EnabledOutput.Replace("\"FirewallService\":\"Running\"", "\"FirewallService\":\"Stopped\"", StringComparison.Ordinal));
        var assessment = WslCoverageAssessor.Assess(Snapshot(query));

        Assert.AreEqual(WslCoverageStatus.ServiceNotRunning, assessment.Status);
        Assert.IsFalse(assessment.IsCertain);
        StringAssert.Contains(assessment.Summary, "Stopped");
    }

    [TestMethod]
    public void MissingWslSettingIsNotReportedAsOff()
    {
        var query = HyperVFirewallQuery.Parse("""{"Version":1,"Outcome":"Ok","FirewallService":"Running","WslCreator":false,"Setting":null,"Profiles":[],"Rules":null}""");
        var assessment = WslCoverageAssessor.Assess(Snapshot(query));

        Assert.AreEqual(WslCoverageStatus.NoWslSetting, assessment.Status);
        Assert.IsFalse(assessment.IsCertain);
        StringAssert.Contains(assessment.Summary, "not reported as off");
    }

    [TestMethod]
    public void AbsentWslAndConfigOverridesAreExplained()
    {
        var absent = WslCoverageAssessor.Assess(Snapshot(HyperVFirewallQuery.Parse(EnabledOutput), new WslPresence(0, false, WslConfigSettings.Missing)));
        Assert.IsTrue(absent.Notes.Any(note => note.Contains("does not appear to be set up", StringComparison.Ordinal)));

        var config = WslConfigSettings.Parse("""
            # comment
            [wsl2]
            memory=4GB
            firewall = false # turned off
            networkingMode=mirrored
            [experimental]
            firewall=true
            """);
        Assert.AreEqual("false", config.Firewall);
        Assert.AreEqual("mirrored", config.NetworkingMode);
        var overridden = WslCoverageAssessor.Assess(Snapshot(HyperVFirewallQuery.Parse(EnabledOutput), new WslPresence(2, true, config)));
        Assert.IsTrue(overridden.Notes.Any(note => note.Contains("firewall=false", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void DetailsNameTheSourceAndTime()
    {
        var details = WslCoverageAssessor.Details(Snapshot(HyperVFirewallQuery.Parse(EnabledOutput)));

        Assert.IsTrue(details[0].Contains("active store", StringComparison.Ordinal) && details[0].Contains("Read-only", StringComparison.Ordinal));
        Assert.IsTrue(details.Any(line => line.StartsWith("Read at:", StringComparison.Ordinal)));
        Assert.IsTrue(details.Any(line => line.Contains("16", StringComparison.Ordinal) && line.Contains("10 specific to WSL", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void QueryScriptOnlyReads()
    {
        var commands = Regex.Matches(WslCoverageReader.QueryScript, @"(?<![\w$-])([A-Z][A-Za-z]+)-[A-Z][A-Za-z]+").Select(match => match.Groups[1].Value).Distinct().ToArray();

        CollectionAssert.AreEquivalent(new[] { "Get", "Where", "ForEach", "ConvertTo" }, commands);
        Assert.IsFalse(WslCoverageReader.QueryScript.Contains('"'), "The script is passed as one argument and must not contain double quotes.");
    }
}

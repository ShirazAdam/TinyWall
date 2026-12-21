using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModernTinyWall.Models;
using ModernTinyWall.Services;
using ModernTinyWall.TinyWall;
using ModernTinyWall.ViewModels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace ModernTinyWall.Exceptions.Tests;

[TestClass]
public sealed class ConnectivityRepairTests
{
    private const string App = @"C:\Program Files\Example\app.exe";
    private const string Other = @"C:\Program Files\Other\other.exe";
    private static readonly DateTimeOffset Now = new(2030, 1, 15, 12, 0, 0, TimeSpan.Zero);

    #region Evidence

    [TestMethod]
    public void ApplicationsAreListedFromBlockedRecordsInsideTheWindowOnly()
    {
        var entries = new[]
        {
            Entry(App, "Blocked", "203.0.113.8", "443", Now.AddMinutes(-10)),
            Entry(App, "Blocked", "203.0.113.9", "443", Now.AddMinutes(-5), localPort: "50001"),
            Entry(Other, "Blocked", "203.0.113.8", "443", Now.AddMinutes(-2)),
            Entry(@"C:\Old\old.exe", "Blocked", "203.0.113.8", "443", Now.AddHours(-3)),
            Entry(@"C:\Tools\established.exe", "Established", "203.0.113.8", "443", Now.AddMinutes(-1))
        };

        var choices = RepairEvidenceBuilder.ListApplications(entries, RepairWindow.Default, Now);

        Assert.HasCount(2, choices);
        Assert.AreEqual(Other, choices[0].Application.Identity);
        Assert.AreEqual(App, choices[1].Application.Identity);
        Assert.AreEqual(2, choices[1].BlockedRecords);
        Assert.AreEqual(Now.AddMinutes(-5), choices[1].LastBlocked);
    }

    [TestMethod]
    public void EvidenceGroupsBlockedRecordsByDestinationAndKeepsOtherStatesSeparate()
    {
        var entries = new[]
        {
            Entry(App, "Blocked", "203.0.113.8", "443", Now.AddMinutes(-20), first: Now.AddMinutes(-30)),
            Entry(App, "Blocked", "203.0.113.8", "443", Now.AddMinutes(-2), localPort: "50001"),
            Entry(App, "Blocked", "203.0.113.8", "80", Now.AddMinutes(-3)),
            Entry(App, "Established", "203.0.113.20", "443", Now.AddMinutes(-4)),
            Entry(App, "Blocked", "203.0.113.50", "443", Now.AddHours(-2)),
            Entry(Other, "Blocked", "203.0.113.8", "443", Now.AddMinutes(-1))
        };

        var evidence = RepairEvidenceBuilder.Build(entries, App, RepairWindow.Default, Now, Tracking());

        Assert.HasCount(2, evidence.Blocks);
        var https = evidence.Blocks.Single(block => block.RemotePort == "443");
        Assert.AreEqual(2, https.SampledRecords);
        Assert.AreEqual(Now.AddMinutes(-30), https.FirstSampled);
        Assert.AreEqual(Now.AddMinutes(-2), https.LastSampled);
        Assert.AreEqual(3, evidence.BlockedRecords);
        Assert.AreEqual(1, evidence.OtherRecords);
        Assert.AreEqual("80", evidence.Blocks[1].RemotePort);
    }

    [TestMethod]
    public void PartiallyCoveredWindowIsReported()
    {
        var entries = new[] { Entry(App, "Blocked", "203.0.113.8", "443", Now.AddMinutes(-5), first: Now.AddMinutes(-20)) };
        var day = RepairWindow.Options.Single(option => option.Length == TimeSpan.FromHours(24));
        var fifteenMinutes = RepairWindow.Options.Single(option => option.Length == TimeSpan.FromMinutes(15));

        var partial = RepairEvidenceBuilder.Build(entries, App, day, Now, Tracking());
        var covered = RepairEvidenceBuilder.Build(entries, App, fifteenMinutes, Now, Tracking());

        Assert.AreEqual(Now.AddMinutes(-20), partial.OldestRetained);
        Assert.IsTrue(partial.Limitations.Any(text => text.Contains("oldest retained record") && text.Contains("partly covered")));
        Assert.IsFalse(covered.Limitations.Any(text => text.Contains("oldest retained record")));
    }

    [TestMethod]
    public void TrackingAndExclusionSettingsAreReported()
    {
        var entries = new[] { Entry(App, "Blocked", "203.0.113.8", "443", Now.AddMinutes(-5)) };

        var off = RepairEvidenceBuilder.Build(entries, App, RepairWindow.Default, Now, Tracking(enabled: false));
        var unknown = RepairEvidenceBuilder.Build(entries, App, RepairWindow.Default, Now, Tracking(enabled: null));
        var excluded = RepairEvidenceBuilder.Build(entries, App, RepairWindow.Default, Now, Tracking(true, App));
        var otherExcluded = RepairEvidenceBuilder.Build(entries, App, RepairWindow.Default, Now, Tracking(true, Other));
        var tracking = RepairEvidenceBuilder.Build(entries, App, RepairWindow.Default, Now, Tracking());

        Assert.IsTrue(off.Limitations.Contains(RepairLimitations.TrackingOff));
        Assert.IsTrue(unknown.Limitations.Contains(RepairLimitations.TrackingUnknown));
        Assert.IsTrue(excluded.Limitations.Contains(RepairLimitations.ApplicationExcluded));
        Assert.IsTrue(otherExcluded.Limitations.Contains(RepairLimitations.ExclusionsConfigured));
        Assert.IsFalse(otherExcluded.Limitations.Contains(RepairLimitations.ApplicationExcluded));
        Assert.IsFalse(tracking.Limitations.Contains(RepairLimitations.TrackingOff));
        Assert.IsFalse(tracking.Limitations.Contains(RepairLimitations.ExclusionsConfigured));
    }

    [TestMethod]
    public void MissingOrUnreadableHistoryIsNeverPresentedAsNoBlocks()
    {
        var none = RepairEvidenceBuilder.Build(Array.Empty<ConnectionHistoryEntry>(), App, RepairWindow.Default, Now, Tracking());
        var unreadable = RepairEvidenceBuilder.Build(
            Array.Empty<ConnectionHistoryEntry>(), App, RepairWindow.Default, Now, Tracking(), "database is locked");

        Assert.IsEmpty(none.Blocks);
        Assert.IsTrue(none.Limitations.Contains(RepairLimitations.NoHistory));
        Assert.IsNull(none.HistoryUnavailable);
        Assert.AreEqual("database is locked", unreadable.HistoryUnavailable);
        Assert.IsTrue(unreadable.Limitations.Any(text => text.Contains("database is locked")));
        Assert.IsFalse(unreadable.Limitations.Contains(RepairLimitations.NoHistory));
    }

    [TestMethod]
    public void EveryViewStatesSamplingAndNoCausationAndExplainsIdentitiesWithoutAPath()
    {
        var cases = new (string Identity, RepairIdentityKind Kind, string? Limitation)[]
        {
            (App, RepairIdentityKind.ExecutablePath, null),
            ("S-1-15-2-1-2-3-4-5-6-7", RepairIdentityKind.PackageIdentity, RepairLimitations.PackageIdentity),
            ("svchost.exe (1234)", RepairIdentityKind.NameOnly, RepairLimitations.NameOnly),
            ("System", RepairIdentityKind.System, RepairLimitations.SystemIdentity)
        };

        foreach (var (identity, kind, limitation) in cases)
        {
            var entries = new[] { Entry(identity, "Blocked", "203.0.113.8", "443", Now.AddMinutes(-5)) };
            var evidence = RepairEvidenceBuilder.Build(entries, identity, RepairWindow.Default, Now, Tracking());

            Assert.AreEqual(kind, evidence.Application.Kind, identity);
            Assert.HasCount(1, evidence.Blocks);
            if (limitation is not null)
                Assert.IsTrue(evidence.Limitations.Contains(limitation), identity);
            Assert.AreEqual(RepairLimitations.SampledHistory, evidence.Limitations[evidence.Limitations.Count - 2], identity);
            Assert.AreEqual(RepairLimitations.NoCausation, evidence.Limitations[evidence.Limitations.Count - 1], identity);
        }
    }

    [TestMethod]
    public void ApplicationIsOnlyAnExecutablePathWhenHistoryRecordedAFullPath()
    {
        var normalised = RepairApplication.Classify(@"\\?\C:\Apps\..\Example\app.exe");

        Assert.AreEqual(RepairIdentityKind.ExecutablePath, normalised.Kind);
        Assert.AreEqual(@"C:\Example\app.exe", normalised.ExecutablePath);
        Assert.AreEqual(RepairIdentityKind.NameOnly, RepairApplication.Classify("app.exe").Kind);
        Assert.AreEqual(RepairIdentityKind.NameOnly, RepairApplication.Classify(@"folder\app.exe").Kind);
        Assert.AreEqual(RepairIdentityKind.PackageIdentity, RepairApplication.Classify("S-1-15-2-1-2-3").Kind);
        Assert.AreEqual(RepairIdentityKind.System, RepairApplication.Classify("system").Kind);
    }

    #endregion

    #region Rule scope

    [TestMethod]
    public void ScopeIsTheSingleObservedOutboundDestination()
    {
        var application = RepairApplication.Classify(App);

        Assert.IsTrue(RepairRuleScope.TryCreate(application, Observed("tcp", "203.0.113.8", " 443 ", "Out"), out var scope, out var refusal));
        Assert.IsNull(refusal);
        Assert.AreEqual(App, scope.ExecutablePath);
        Assert.AreEqual(Protocol.TCP, scope.Protocol);
        Assert.AreEqual(IPAddress.Parse("203.0.113.8"), scope.RemoteAddress);
        Assert.AreEqual(443, scope.RemotePort);

        Assert.IsTrue(RepairRuleScope.TryCreate(application, Observed("UDP", "2001:db8::10", "53", "OUT"), out var v6, out _));
        Assert.AreEqual(Protocol.UDP, v6.Protocol);
        Assert.AreEqual(IPAddress.Parse("2001:db8::10"), v6.RemoteAddress);
    }

    [TestMethod]
    [DataRow("TCP", "203.0.113.8", "443", "In", "Not outbound")]
    [DataRow("TCP", "203.0.113.8", "443", "In/Out", "Direction unclear")]
    [DataRow("TCP", "203.0.113.8", "443", "", "Direction unclear")]
    [DataRow("ICMPv4", "203.0.113.8", "0", "Out", "Protocol not supported")]
    [DataRow("TCP", "", "443", "Out", "Destination incomplete")]
    [DataRow("TCP", "0.0.0.0", "443", "Out", "Destination incomplete")]
    [DataRow("TCP", "::", "443", "Out", "Destination incomplete")]
    [DataRow("TCP", "203.0.113", "443", "Out", "Destination incomplete")]
    [DataRow("TCP", "203.0.113.8", "", "Out", "Destination incomplete")]
    [DataRow("TCP", "203.0.113.8", "0", "Out", "Destination incomplete")]
    [DataRow("TCP", "203.0.113.8", "65536", "Out", "Destination incomplete")]
    [DataRow("TCP", "203.0.113.8", "-1", "Out", "Destination incomplete")]
    public void ScopeIsRefusedWhenTheObservationCannotSupportAPreciseOutboundRule(
        string protocol, string address, string port, string direction, string summary)
    {
        var created = RepairRuleScope.TryCreate(
            RepairApplication.Classify(App), Observed(protocol, address, port, direction), out var scope, out var refusal);

        Assert.IsFalse(created);
        Assert.IsNull(scope);
        Assert.IsNotNull(refusal);
        Assert.AreEqual(summary, refusal.Summary);
        Assert.IsFalse(string.IsNullOrWhiteSpace(refusal.Reason));
    }

    [TestMethod]
    public void ScopeIsRefusedForApplicationsHistoryDoesNotIdentifyByExecutablePath()
    {
        foreach (var identity in new[] { "S-1-15-2-1-2-3", "svchost.exe (1234)", "System" })
        {
            var created = RepairRuleScope.TryCreate(
                RepairApplication.Classify(identity), Observed("TCP", "203.0.113.8", "443", "Out"), out _, out var refusal);

            Assert.IsFalse(created, identity);
            Assert.IsNotNull(refusal, identity);
            Assert.AreEqual("No executable path", refusal.Summary, identity);
        }
    }

    #endregion

    #region Exception review and conflicts

    [TestMethod]
    public void OnlyExceptionsForTheSameExecutableItsServicesAndAllApplicationsAreListed()
    {
        var review = Review(
            Row(new ExecutableSubject(App), new TcpUdpPolicy { AllowedRemoteTcpConnectPorts = "443" }),
            Row(new ServiceSubject(App, "ExampleService"), HardBlockPolicy.Instance),
            Row(GlobalSubject.Instance, new UnrestrictedPolicy()),
            Row(new ExecutableSubject(Other), HardBlockPolicy.Instance),
            Row(new ExecutableSubject(App + ".bak"), HardBlockPolicy.Instance));

        Assert.HasCount(3, review.Matches);
        Assert.AreEqual(RepairMatchKind.Executable, review.Matches[0].Kind);
        Assert.AreEqual(RepairMatchKind.Service, review.Matches[1].Kind);
        Assert.AreEqual(RepairMatchKind.AllApplications, review.Matches[2].Kind);
        Assert.IsTrue(review.CanPreviewRule);
        StringAssert.Contains(RepairExceptionReviewer.CoverageNote, "not evaluated");
    }

    [TestMethod]
    public void HardBlockForTheExecutableStopsEveryRuleIncludingPermanentOnes()
    {
        var review = Review(Row(new ExecutableSubject(App), HardBlockPolicy.Instance));

        Assert.IsFalse(review.CanPreviewRule);
        foreach (var duration in RepairDuration.Options)
        {
            var result = RepairProposalBuilder.Create(Scope(), review, duration);
            Assert.IsFalse(result.IsAllowed, duration.Label);
            Assert.AreEqual(RepairExceptionReviewer.HardBlockReason, result.Refusal, duration.Label);
        }
    }

    [TestMethod]
    public void HardBlockForAllApplicationsStopsEveryRule()
    {
        var review = Review(Row(GlobalSubject.Instance, HardBlockPolicy.Instance));

        Assert.IsFalse(review.CanPreviewRule);
        Assert.AreEqual(RepairExceptionReviewer.GlobalHardBlockReason, review.RuleBlockedReason);
        Assert.IsFalse(RepairProposalBuilder.Create(Scope(), review, RepairDuration.Default).IsAllowed);
    }

    [TestMethod]
    public void ExistingUnrestrictedAllowMakesADestinationRuleRedundant()
    {
        var review = Review(Row(new ExecutableSubject(App), new UnrestrictedPolicy()));

        Assert.AreEqual(RepairExceptionReviewer.AlreadyUnrestrictedReason, review.RuleBlockedReason);
        Assert.IsFalse(RepairProposalBuilder.Create(Scope(), review, RepairDuration.Default).IsAllowed);
    }

    [TestMethod]
    public void PermanentRuleIsUnavailableWhenItWouldMergeIntoOrWidenAnExistingPermanentException()
    {
        var permanent = RepairDuration.Options.Single(option => option.IsPermanent);

        var localOnly = Review(Row(new ExecutableSubject(App), new UnrestrictedPolicy { LocalNetworkOnly = true }));
        Assert.AreEqual(RepairExceptionReviewer.WideningReason, localOnly.PermanentUnavailableReason);
        Assert.AreEqual(RepairExceptionReviewer.WideningReason, RepairProposalBuilder.Create(Scope(), localOnly, permanent).Refusal);
        var temporary = RepairProposalBuilder.Create(Scope(), localOnly, RepairDuration.Default);
        Assert.IsTrue(temporary.IsAllowed, temporary.Refusal);
        Assert.IsNotEmpty(temporary.Proposal.Warnings);
        StringAssert.Contains(temporary.Proposal.Preview, "Check before saving");

        var ruleList = Review(Row(new ExecutableSubject(App), OneRule()));
        Assert.AreEqual(RepairExceptionReviewer.MergeReason, RepairProposalBuilder.Create(Scope(), ruleList, permanent).Refusal);
        Assert.IsTrue(RepairProposalBuilder.Create(Scope(), ruleList, RepairDuration.Default).IsAllowed);
    }

    [TestMethod]
    public void PermanentRuleRemainsAvailableWhenNothingPermanentWouldBeMerged()
    {
        var permanent = RepairDuration.Options.Single(option => option.IsPermanent);
        var reviews = new[]
        {
            Review(),
            Review(Row(new ExecutableSubject(App), OneRule(), AppExceptionTimer.FOR_1_HOUR)),
            Review(Row(new ExecutableSubject(App), new TcpUdpPolicy { AllowedRemoteTcpConnectPorts = "80" })),
            Review(Row(new ServiceSubject(App, "ExampleService"), OneRule()))
        };

        foreach (var review in reviews)
        {
            var result = RepairProposalBuilder.Create(Scope(), review, permanent);
            Assert.IsTrue(result.IsAllowed, result.Refusal);
        }
    }

    [TestMethod]
    public void ServiceHardBlockIsAWarningNotARefusal()
    {
        var review = Review(Row(new ServiceSubject(App, "ExampleService"), HardBlockPolicy.Instance));

        Assert.IsTrue(review.CanPreviewRule);
        Assert.AreEqual(RepairMatchKind.Service, review.Matches.Single().Kind);
        StringAssert.Contains(review.Matches.Single().Note, "Possible match only");
        Assert.HasCount(1, review.Warnings);
        var result = RepairProposalBuilder.Create(Scope(), review, RepairDuration.Default);
        Assert.IsTrue(result.IsAllowed, result.Refusal);
        StringAssert.Contains(result.Proposal.Preview, "hard block exists for a service");
    }

    [TestMethod]
    public void ExpiredExceptionsAreListedButNeverBlockAnything()
    {
        var expired = Row(new ExecutableSubject(App), HardBlockPolicy.Instance, AppExceptionTimer.FOR_5_MINUTES, DateTime.Now.AddMinutes(-10));

        var review = Review(expired);

        Assert.HasCount(1, review.Matches);
        StringAssert.Contains(review.Matches[0].Note, "Expired");
        Assert.IsTrue(review.CanPreviewRule);
        Assert.IsNull(review.PermanentUnavailableReason);
    }

    [TestMethod]
    public void FingerprintIgnoresTheLiveCountdownAndUnrelatedRulesButDetectsRealChanges()
    {
        var id = Guid.NewGuid();
        var first = new ExceptionRow(id, "app.exe", "Executable", App, "Rule list (1)", "2030/01/15 12:00", Duration: "Expires in 5 min");
        var unrelated = new ExceptionRow(Guid.NewGuid(), "other.exe", "Executable", Other, "Hard block", "2030/01/15 12:00");
        var baseline = Review(first).Fingerprint;

        Assert.AreEqual(baseline, Review(first with { Duration = "Expires in 4 min" }).Fingerprint);
        Assert.AreEqual(baseline, Review(first, unrelated).Fingerprint);
        Assert.AreNotEqual(baseline, Review(first with { Policy = "Hard block" }).Fingerprint);
        Assert.AreNotEqual(baseline, Review(first with { Duration = "Permanent" }).Fingerprint);
        Assert.AreNotEqual(baseline, Review(first with { Id = Guid.NewGuid() }).Fingerprint);
        Assert.AreNotEqual(baseline, Review().Fingerprint);
        Assert.AreNotEqual(baseline, Review(first, Row(GlobalSubject.Instance, HardBlockPolicy.Instance)).Fingerprint);
    }

    #endregion

    #region Proposal

    [TestMethod]
    public void TemporaryProposalDescribesAnOutboundDestinationRuleWithItsScopeAndDuration()
    {
        var result = RepairProposalBuilder.Create(Scope(), Review(), RepairDuration.Default);

        Assert.IsTrue(result.IsAllowed, result.Refusal);
        var proposal = result.Proposal;
        Assert.AreEqual(FirewallPromptDecision.AllowOnce, proposal.Decision);
        Assert.AreEqual(AppExceptionTimer.FOR_5_MINUTES, proposal.Duration.Timer);
        Assert.AreEqual(EventLogEvent.BLOCKED, proposal.Entry.Event);
        Assert.AreEqual(RuleDirection.Out, proposal.Entry.Direction);
        Assert.AreEqual(Protocol.TCP, proposal.Entry.Protocol);
        Assert.AreEqual("203.0.113.8", proposal.Entry.RemoteIp);
        Assert.AreEqual(443, proposal.Entry.RemotePort);
        Assert.AreEqual(App, proposal.Entry.AppPath);
        StringAssert.Contains(proposal.Preview, App);
        StringAssert.Contains(proposal.Preview, "Allow outbound TCP to 203.0.113.8, 443.");
        StringAssert.Contains(proposal.Preview, "Destination: only 203.0.113.8");
        StringAssert.Contains(proposal.Preview, "only TCP port 443");
        StringAssert.Contains(proposal.Preview, "outbound only");
        StringAssert.Contains(proposal.Preview, "Duration: 5 minutes");
        StringAssert.Contains(proposal.Preview, "not known that this rule will fix");
        Assert.DoesNotContain("any destination", proposal.Preview);
        Assert.DoesNotContain("hard blocks for this executable will be removed", proposal.Preview);
    }

    [TestMethod]
    public void PermanentProposalStillNamesOneDestinationAndOnlyPermanentDurationsUseTheDestinationDecision()
    {
        foreach (var duration in RepairDuration.Options)
        {
            var result = RepairProposalBuilder.Create(Scope(), Review(), duration);

            Assert.IsTrue(result.IsAllowed, duration.Label);
            Assert.AreEqual(
                duration.IsPermanent ? FirewallPromptDecision.AllowDestinationAlways : FirewallPromptDecision.AllowOnce,
                result.Proposal.Decision, duration.Label);
            StringAssert.Contains(result.Proposal.Preview, "Destination: only 203.0.113.8");
        }

        var permanent = RepairProposalBuilder.Create(Scope(), Review(), RepairDuration.Options.Single(option => option.IsPermanent));
        Assert.IsTrue(permanent.IsAllowed, permanent.Refusal);
        StringAssert.Contains(permanent.Proposal.Preview, "Duration: permanent");
        StringAssert.Contains(permanent.Proposal.Preview, "no active application-wide hard block was found");
    }

    [TestMethod]
    public void ProposalIsRefusedForADurationThatIsNotOffered()
    {
        var result = RepairProposalBuilder.Create(Scope(), Review(), new RepairDuration("Custom", AppExceptionTimer.Invalid));

        Assert.IsFalse(result.IsAllowed);
        StringAssert.Contains(result.Refusal, "listed durations");
    }

    [TestMethod]
    public void UndoIsOfferedOnlyForOneNewAppliedRecordThatMentionsTheExecutable()
    {
        var known = new RuleChangeRecord(Guid.NewGuid(), Now, "Add: Executable " + App, "Applied", true);
        var applied = new RuleChangeRecord(Guid.NewGuid(), Now, "Add: Executable " + App.ToUpperInvariant(), "Applied", true);
        var records = new[]
        {
            known,
            applied,
            new RuleChangeRecord(Guid.NewGuid(), Now, "Add: Executable " + Other, "Applied", true),
            new RuleChangeRecord(Guid.NewGuid(), Now, "Add: Executable " + App, "Undone"),
            new RuleChangeRecord(Guid.NewGuid(), Now, "Add: Executable " + App, "Applied; undo unavailable")
        };

        Assert.AreEqual(applied.Id, RepairUndo.FindAppliedChange([known.Id], records, App)?.Id);
        Assert.IsNull(RepairUndo.FindAppliedChange([known.Id, applied.Id], records, App));
        var ambiguous = records.Append(new RuleChangeRecord(Guid.NewGuid(), Now, "Add: Executable " + App, "Applied", true));
        Assert.IsNull(RepairUndo.FindAppliedChange([known.Id], ambiguous, App));
    }

    #endregion

    #region Service with the guarded store

    [TestMethod]
    public async Task AnalysisCombinesObservedBlocksExceptionsAndTheLimitsOfHistory()
    {
        using var fixture = new Fixture();
        await fixture.SeedAsync(
            Blocked(App, "203.0.113.8", "443"),
            Blocked(App, "198.51.100.7", "8443", "UDP"),
            new ConnectionRow(App, App, "TCP", "50002", "192.168.1.2", "443", "203.0.113.20", "Established", "Out"));
        fixture.Client.Config.ActiveProfile.AppExceptions.Add(
            new FirewallExceptionV3(new ExecutableSubject(App), new TcpUdpPolicy { AllowedRemoteTcpConnectPorts = "80" }));

        var analysis = await fixture.Service.AnalyseAsync(App, RepairWindow.Default);

        Assert.HasCount(2, analysis.Evidence.Blocks);
        Assert.AreEqual(1, analysis.Evidence.OtherRecords);
        Assert.IsNull(analysis.ExceptionsUnavailable);
        Assert.IsNotNull(analysis.Review);
        Assert.HasCount(1, analysis.Review.Matches);
        Assert.AreEqual(fixture.History.GetCoverageText(), analysis.CoverageText);
        Assert.IsTrue(analysis.Evidence.Limitations.Contains(RepairLimitations.NoCausation));
        Assert.IsFalse(analysis.Evidence.Limitations.Contains(RepairLimitations.TrackingOff));
        Assert.AreEqual(0, fixture.Client.Writes);
    }

    [TestMethod]
    public async Task ApplyingATemporaryRuleAddsOneNarrowOutboundRuleThatCanBeUndone()
    {
        using var fixture = new Fixture();
        await fixture.SeedAsync(Blocked(App, "203.0.113.8", "443"), Blocked(App, "198.51.100.7", "8443", "UDP"));
        var (analysis, proposal) = await PreviewAsync(fixture);

        var result = await fixture.Service.ApplyAsync(analysis, proposal);

        Assert.IsTrue(result.Applied, result.Message);
        Assert.AreEqual(1, fixture.Client.Writes);
        var exception = fixture.Client.Config.ActiveProfile.AppExceptions.Single();
        Assert.AreEqual(AppExceptionTimer.FOR_5_MINUTES, exception.Timer);
        Assert.IsTrue(string.Equals(App, ((ExecutableSubject)exception.Subject).ExecutablePath, StringComparison.OrdinalIgnoreCase));
        var rule = ((RuleListPolicy)exception.Policy).Rules.Single();
        Assert.AreEqual(RuleAction.Allow, rule.Action);
        Assert.AreEqual(RuleDirection.Out, rule.Direction);
        Assert.AreEqual(Protocol.TCP, rule.Protocol);
        Assert.AreEqual("203.0.113.8", rule.RemoteAddresses);
        Assert.AreEqual("443", rule.RemotePorts);
        Assert.IsNull(rule.LocalPorts);
        Assert.IsNotNull(result.UndoChangeId);

        var undo = await fixture.Service.UndoAsync(result.UndoChangeId.Value);

        Assert.IsTrue(undo.Success, undo.Message);
        Assert.IsEmpty(fixture.Client.Config.ActiveProfile.AppExceptions);
        Assert.AreEqual(2, fixture.Client.Writes);
    }

    [TestMethod]
    public async Task PermanentRuleIsSavedAsOneDestinationRuleAndLeavesOtherExceptionsAlone()
    {
        using var fixture = new Fixture();
        await fixture.SeedAsync(Blocked(App, "203.0.113.8", "443"));
        var unrelated = new FirewallExceptionV3(new ExecutableSubject(Other), HardBlockPolicy.Instance);
        fixture.Client.Config.ActiveProfile.AppExceptions.Add(unrelated);
        var (analysis, proposal) = await PreviewAsync(fixture, RepairDuration.Options.Single(option => option.IsPermanent));

        var result = await fixture.Service.ApplyAsync(analysis, proposal);

        Assert.IsTrue(result.Applied, result.Message);
        var exceptions = fixture.Client.Config.ActiveProfile.AppExceptions;
        Assert.HasCount(2, exceptions);
        Assert.IsTrue(exceptions.Any(exception => exception.Id == unrelated.Id && exception.Policy is HardBlockPolicy));
        var added = exceptions.Single(exception => exception.Id != unrelated.Id);
        Assert.AreEqual(AppExceptionTimer.Permanent, added.Timer);
        var rule = ((RuleListPolicy)added.Policy).Rules.Single();
        Assert.AreEqual("203.0.113.8", rule.RemoteAddresses);
        Assert.AreEqual("443", rule.RemotePorts);
        Assert.AreEqual(RuleDirection.Out, rule.Direction);
    }

    [TestMethod]
    public async Task ExceptionsChangedAfterThePreviewAreNeverOverwritten()
    {
        using var fixture = new Fixture();
        await fixture.SeedAsync(Blocked(App, "203.0.113.8", "443"));
        var (analysis, proposal) = await PreviewAsync(fixture);
        fixture.Client.Config.ActiveProfile.AppExceptions.Add(new FirewallExceptionV3(new ExecutableSubject(App), HardBlockPolicy.Instance));

        var result = await fixture.Service.ApplyAsync(analysis, proposal);

        Assert.IsFalse(result.Applied);
        Assert.IsTrue(result.NeedsRefresh);
        Assert.IsNull(result.UndoChangeId);
        StringAssert.Contains(result.Message, "changed since this preview");
        Assert.AreEqual(0, fixture.Client.Writes);
        Assert.HasCount(1, fixture.Client.Config.ActiveProfile.AppExceptions);
        Assert.IsInstanceOfType<HardBlockPolicy>(fixture.Client.Config.ActiveProfile.AppExceptions.Single().Policy);
    }

    [TestMethod]
    public async Task AnyRelatedChangeAfterThePreviewRequiresAFreshReviewEvenWhenItDoesNotConflict()
    {
        using var fixture = new Fixture();
        await fixture.SeedAsync(Blocked(App, "203.0.113.8", "443"));
        var (analysis, proposal) = await PreviewAsync(fixture);
        fixture.Client.Config.ActiveProfile.AppExceptions.Add(
            new FirewallExceptionV3(new ExecutableSubject(App), new TcpUdpPolicy { AllowedRemoteTcpConnectPorts = "80" }));

        var result = await fixture.Service.ApplyAsync(analysis, proposal);

        Assert.IsFalse(result.Applied);
        Assert.IsTrue(result.NeedsRefresh);
        StringAssert.Contains(result.Message, "changed since this preview");
        Assert.AreEqual(0, fixture.Client.Writes);
        Assert.HasCount(1, fixture.Client.Config.ActiveProfile.AppExceptions);
    }

    [TestMethod]
    public async Task ChangesToUnrelatedExceptionsDoNotBlockTheSave()
    {
        using var fixture = new Fixture();
        await fixture.SeedAsync(Blocked(App, "203.0.113.8", "443"));
        var (analysis, proposal) = await PreviewAsync(fixture);
        fixture.Client.Config.ActiveProfile.AppExceptions.Add(new FirewallExceptionV3(new ExecutableSubject(Other), HardBlockPolicy.Instance));

        var result = await fixture.Service.ApplyAsync(analysis, proposal);

        Assert.IsTrue(result.Applied, result.Message);
        Assert.HasCount(2, fixture.Client.Config.ActiveProfile.AppExceptions);
    }

    [TestMethod]
    public async Task ServiceConflictWhileSavingIsReportedAndNothingIsApplied()
    {
        using var fixture = new Fixture();
        await fixture.SeedAsync(Blocked(App, "203.0.113.8", "443"));
        var (analysis, proposal) = await PreviewAsync(fixture);
        fixture.Client.ChangeBeforeNextWrite = true;

        var result = await fixture.Service.ApplyAsync(analysis, proposal);

        Assert.IsFalse(result.Applied);
        Assert.IsTrue(result.NeedsRefresh);
        Assert.IsNull(result.UndoChangeId);
        StringAssert.Contains(result.Message, "Settings changed while");
        Assert.IsEmpty(fixture.Client.Config.ActiveProfile.AppExceptions);
    }

    [TestMethod]
    public async Task UnavailableExceptionsPreventAPreviewAndAnySave()
    {
        using var fixture = new Fixture();
        await fixture.SeedAsync(Blocked(App, "203.0.113.8", "443"));
        var (reviewed, proposal) = await PreviewAsync(fixture);

        fixture.Client.Unavailable = true;
        var unavailable = await fixture.Service.AnalyseAsync(App, RepairWindow.Default);
        var recheck = await fixture.Service.ApplyAsync(reviewed, proposal);
        var withoutReview = await fixture.Service.ApplyAsync(unavailable, proposal);

        Assert.IsNull(unavailable.Review);
        StringAssert.Contains(unavailable.ExceptionsUnavailable, "could not be read");
        Assert.HasCount(1, unavailable.Evidence.Blocks);
        Assert.IsFalse(recheck.Applied);
        StringAssert.Contains(recheck.Message, "could not be checked again");
        Assert.IsFalse(withoutReview.Applied);
        StringAssert.Contains(withoutReview.Message, "could not be read when this was reviewed");
        Assert.AreEqual(0, fixture.Client.Writes);
    }

    [TestMethod]
    public async Task UnreadableHistoryIsReportedWhileExceptionsAreStillReviewed()
    {
        using var fixture = new Fixture();
        File.WriteAllBytes(fixture.HistoryDatabase, Enumerable.Repeat((byte)'x', 4096).ToArray());

        var analysis = await fixture.Service.AnalyseAsync(App, RepairWindow.Default);
        var applications = await fixture.Service.GetApplicationsAsync(RepairWindow.Default);

        Assert.IsNotNull(analysis.Evidence.HistoryUnavailable);
        Assert.IsEmpty(analysis.Evidence.Blocks);
        Assert.IsTrue(analysis.Evidence.Limitations.Any(text => text.Contains("could not be read")));
        Assert.IsNotNull(analysis.Review);
        Assert.IsNotNull(applications.Unavailable);
        Assert.IsEmpty(applications.Choices);
    }

    [TestMethod]
    public async Task UnreadableOptionsAreReportedAsUnknownTrackingState()
    {
        using var fixture = new Fixture();
        await fixture.SeedAsync(Blocked(App, "203.0.113.8", "443"));
        fixture.Options.Fail = true;

        var analysis = await fixture.Service.AnalyseAsync(App, RepairWindow.Default);

        Assert.IsTrue(analysis.Evidence.Limitations.Contains(RepairLimitations.TrackingUnknown));
        Assert.HasCount(1, analysis.Evidence.Blocks);
    }

    [TestMethod]
    public async Task ChangeForADifferentApplicationThanReviewedIsRefused()
    {
        using var fixture = new Fixture();
        await fixture.SeedAsync(Blocked(App, "203.0.113.8", "443"));
        var (analysis, proposal) = await PreviewAsync(fixture);
        var otherScope = proposal.Scope with { ExecutablePath = Other };
        Assert.IsNotNull(analysis.Review);
        var otherProposal = RepairProposalBuilder.Create(otherScope, analysis.Review, RepairDuration.Default).Proposal;
        Assert.IsNotNull(otherProposal);

        var result = await fixture.Service.ApplyAsync(analysis, otherProposal);

        Assert.IsFalse(result.Applied);
        StringAssert.Contains(result.Message, "does not match the application");
        Assert.AreEqual(0, fixture.Client.Writes);
    }

    #endregion

    #region View model

    [TestMethod]
    public async Task ViewModelPreviewsOnlyTheSelectedDestinationAndSavesOnlyTheConfirmedProposal()
    {
        using var fixture = new Fixture();
        await fixture.SeedAsync(Blocked(App, "203.0.113.8", "443"), Blocked(App, "203.0.113.9", "443", localPort: "50001"));
        var viewModel = new ConnectivityRepairPageViewModel(fixture.Service);

        await viewModel.LoadAsync();
        Assert.HasCount(1, viewModel.Applications);
        Assert.IsNull(viewModel.SelectedApplication);
        Assert.IsFalse(viewModel.CanApply);
        Assert.AreEqual(ConnectivityRepairPageViewModel.NoSelectionPreview, viewModel.PreviewText);

        await viewModel.SelectApplicationAsync(viewModel.Applications[0]);
        Assert.HasCount(2, viewModel.Blocks);
        Assert.IsFalse(viewModel.CanApply);

        viewModel.SelectBlock(viewModel.Blocks.Single(row => row.RemoteAddress == "203.0.113.8"));
        Assert.IsTrue(viewModel.CanApply);
        StringAssert.Contains(viewModel.PreviewText, "203.0.113.8");
        Assert.DoesNotContain("203.0.113.9", viewModel.PreviewText);
        Assert.AreEqual(0, fixture.Client.Writes);

        var onScreenWhenConfirming = viewModel.Proposal;
        Assert.IsNotNull(onScreenWhenConfirming);
        viewModel.SelectDuration(RepairDuration.Options[1]);
        await viewModel.ApplyAsync(onScreenWhenConfirming);
        Assert.AreEqual(0, fixture.Client.Writes);
        StringAssert.Contains(viewModel.StatusMessage, "preview changed");
        Assert.AreEqual(RepairStatusSeverity.Error, viewModel.StatusSeverity);

        Assert.IsNotNull(viewModel.Proposal);
        await viewModel.ApplyAsync(viewModel.Proposal);

        Assert.AreEqual(1, fixture.Client.Writes);
        Assert.AreEqual(RepairStatusSeverity.Success, viewModel.StatusSeverity);
        Assert.IsTrue(viewModel.HasUndo);
        Assert.IsFalse(viewModel.CanApply);
        Assert.HasCount(1, viewModel.Matches);
        Assert.AreEqual(AppExceptionTimer.FOR_30_MINUTES, fixture.Client.Config.ActiveProfile.AppExceptions.Single().Timer);

        await viewModel.UndoAsync();

        Assert.IsEmpty(fixture.Client.Config.ActiveProfile.AppExceptions);
        Assert.IsFalse(viewModel.HasUndo);
        Assert.IsEmpty(viewModel.Matches);
    }

    [TestMethod]
    public async Task ViewModelExplainsAConflictInsteadOfPreviewingARule()
    {
        using var fixture = new Fixture();
        await fixture.SeedAsync(Blocked(App, "203.0.113.8", "443"));
        fixture.Client.Config.ActiveProfile.AppExceptions.Add(new FirewallExceptionV3(new ExecutableSubject(App), HardBlockPolicy.Instance));
        var viewModel = new ConnectivityRepairPageViewModel(fixture.Service);
        await viewModel.LoadAsync();
        await viewModel.SelectApplicationAsync(viewModel.Applications[0]);

        viewModel.SelectBlock(viewModel.Blocks.Single());

        Assert.IsFalse(viewModel.CanApply);
        StringAssert.StartsWith(viewModel.PreviewText, "No rule is previewed");
        StringAssert.Contains(viewModel.PreviewText, "hard block");
        Assert.AreEqual("No rule: an exception conflicts", viewModel.Blocks.Single().RuleStatus);
        Assert.IsTrue(viewModel.ExceptionNotices.Any(notice => notice.Contains("hard block")));
        Assert.HasCount(1, viewModel.Matches);
    }

    [TestMethod]
    public async Task ViewModelOffersNoRuleForInboundBlocksOrWhenExceptionsCannotBeRead()
    {
        using var fixture = new Fixture();
        await fixture.SeedAsync(Blocked(App, "203.0.113.8", "443", direction: "In"), Blocked(App, "203.0.113.9", "443", localPort: "50001"));
        var viewModel = new ConnectivityRepairPageViewModel(fixture.Service);
        await viewModel.LoadAsync();
        await viewModel.SelectApplicationAsync(viewModel.Applications[0]);

        var inbound = viewModel.Blocks.Single(row => row.RemoteAddress == "203.0.113.8");
        viewModel.SelectBlock(inbound);
        Assert.IsFalse(viewModel.CanApply);
        Assert.AreEqual("No rule: not outbound", inbound.RuleStatus);
        StringAssert.StartsWith(viewModel.PreviewText, "No rule can be previewed for this destination.");

        fixture.Client.Unavailable = true;
        await viewModel.LoadAsync();
        viewModel.SelectBlock(viewModel.Blocks.Single(row => row.RemoteAddress == "203.0.113.9"));
        Assert.IsFalse(viewModel.CanApply);
        StringAssert.Contains(viewModel.PreviewText, "exceptions could not be read");
        StringAssert.Contains(viewModel.ExceptionsSummary, "could not be read");
        Assert.AreEqual(0, fixture.Client.Writes);
    }

    [TestMethod]
    public async Task ViewModelReviewsAChosenExecutableWithoutObservedBlocksAndRejectsRelativePaths()
    {
        using var fixture = new Fixture();
        var viewModel = new ConnectivityRepairPageViewModel(fixture.Service);

        await viewModel.SelectExecutableAsync("app.exe");
        Assert.IsNull(viewModel.SelectedApplication);
        Assert.AreEqual(RepairStatusSeverity.Error, viewModel.StatusSeverity);

        await viewModel.SelectExecutableAsync(App);

        Assert.IsNotNull(viewModel.SelectedApplication);
        Assert.AreEqual(App, viewModel.SelectedApplication.Identity);
        Assert.IsEmpty(viewModel.Blocks);
        StringAssert.Contains(viewModel.EvidenceSummary, "does not show that nothing was blocked");
        Assert.IsFalse(viewModel.CanApply);
        Assert.AreEqual(ConnectivityRepairPageViewModel.NoSelectionPreview, viewModel.PreviewText);
        Assert.IsNotEmpty(viewModel.Limitations);
    }

    #endregion

    private static ConnectionHistoryEntry Entry(
        string application, string state, string address, string port, DateTimeOffset seen,
        string protocol = "TCP", string direction = "Out", string localPort = "50000", DateTimeOffset? first = null) =>
        new($"{application}|{protocol}|{localPort}|{address}|{port}|{state}|{direction}", application, protocol, "192.168.1.2",
            localPort, address, port, state, direction, first ?? seen, seen);

    private static RepairHistoryContext Tracking(bool? enabled = true, params string[] excluded) =>
        new(enabled, excluded, "Tracking active.");

    private static RepairObservedBlock Observed(string protocol, string address, string port, string direction) =>
        new(protocol, address, port, direction, 1, Now.AddMinutes(-3), Now.AddMinutes(-1));

    private static RepairRuleScope Scope() => new(App, Protocol.TCP, IPAddress.Parse("203.0.113.8"), 443);

    private static ExceptionRow Row(
        ExceptionSubject subject, ExceptionPolicy policy, AppExceptionTimer timer = AppExceptionTimer.Permanent, DateTime? created = null)
    {
        var exception = new FirewallExceptionV3(subject, policy) { Timer = timer };
        if (created is { } date)
            exception.CreationDate = date;
        return ExceptionDescriptor.CreateRow(exception);
    }

    private static RuleListPolicy OneRule() => new()
    {
        Rules = [new RuleDef(Guid.Empty, "Existing allow", new ExecutableSubject(App), RuleAction.Allow, RuleDirection.Out, Protocol.TCP, 0) { RemotePorts = "80" }]
    };

    private static RepairExceptionReview Review(params ExceptionRow[] rows) => RepairExceptionReviewer.Review(App, rows);

    private static ConnectionRow Blocked(string path, string address, string port, string protocol = "TCP", string direction = "Out", string localPort = "50000") =>
        new(path, path, protocol, localPort, "192.168.1.2", port, address, "Blocked", direction);

    private static async Task<(RepairAnalysis Analysis, RepairProposal Proposal)> PreviewAsync(
        Fixture fixture, RepairDuration? duration = null, string address = "203.0.113.8", string port = "443")
    {
        var analysis = await fixture.Service.AnalyseAsync(App, RepairWindow.Default);
        var block = analysis.Evidence.Blocks.Single(candidate => candidate.RemoteAddress == address && candidate.RemotePort == port);
        Assert.IsTrue(RepairRuleScope.TryCreate(analysis.Evidence.Application, block, out var scope, out var refusal), refusal?.Reason);
        Assert.IsNotNull(analysis.Review);
        var result = RepairProposalBuilder.Create(scope, analysis.Review, duration ?? RepairDuration.Default);
        Assert.IsTrue(result.IsAllowed, result.Refusal);
        return (analysis, result.Proposal);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), $"TinyWall.Repair.{Guid.NewGuid():N}");

        public Fixture()
        {
            Directory.CreateDirectory(_directory);
            History = new ConnectionHistoryService(new EmptyConnections(), HistoryDatabase);
            Store = new TinyWallExceptionStore(Client, new ApprovingReviewer(), Path.Combine(_directory, "rule-change-history.json"));
            Service = new ConnectivityRepairService(History, Store, Options);
        }

        public string HistoryDatabase => Path.Combine(_directory, "connection-history.db");
        public SettingsClient Client { get; } = new();
        public FakeOptions Options { get; } = new();
        public ConnectionHistoryService History { get; }
        public TinyWallExceptionStore Store { get; }
        public ConnectivityRepairService Service { get; }

        public Task SeedAsync(params ConnectionRow[] rows) => History.RecordSnapshotAsync(rows);

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, recursive: true);
        }
    }

    private sealed class ApprovingReviewer : IRuleChangeReviewer
    {
        public bool Confirm(string preview) => true;
    }

    private sealed class FakeOptions : IOptionsService
    {
        public ModernTinyWallOptions Current { get; private set; } = new() { CollectConnectionHistory = true };
        public bool Fail { get; set; }

        public Task<ModernTinyWallOptions> LoadAsync() =>
            Fail ? throw new IOException("The options file cannot be read.") : Task.FromResult(Current);

        public Task SaveAsync(ModernTinyWallOptions options)
        {
            Current = options;
            return Task.CompletedTask;
        }

        public Task UpdateAsync(Func<ModernTinyWallOptions, ModernTinyWallOptions> update)
        {
            Current = update(Current);
            return Task.CompletedTask;
        }
    }

    private sealed class EmptyConnections : IConnectionsService
    {
        public Task<IReadOnlyList<ConnectionRow>> GetConnectionsAsync(ConnectionQuery query, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ConnectionRow>>([]);

        public Task<ConnectionHistorySnapshot> GetHistorySnapshotAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ConnectionHistorySnapshot([], true));
    }

    private sealed class SettingsClient : IExceptionSettingsClient
    {
        public ServerConfiguration Config { get; private set; } = new() { ActiveProfileName = "Default" };
        public Guid Revision { get; private set; } = Guid.NewGuid();
        public int Writes { get; private set; }
        public bool ChangeBeforeNextWrite { get; set; }
        public bool Unavailable { get; set; }

        public MessageType GetServerConfig(out ServerConfiguration? serverConfig, out ServerState? serverState, ref Guid clientChangeset)
        {
            serverState = null;
            if (Unavailable)
            {
                serverConfig = null;
                return MessageType.COM_ERROR;
            }

            serverConfig = Copy(Config);
            clientChangeset = Revision;
            return MessageType.GET_SETTINGS;
        }

        public TwMessage SetServerConfig(ServerConfiguration serverConfig, Guid clientChangeset)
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
            Config = Copy(serverConfig);
            Revision = Guid.NewGuid();
            return new TwMessagePutSettings(Revision, Copy(Config), null, false);
        }

        private static ServerConfiguration Copy(ServerConfiguration config) =>
            SerialisationHelper.Deserialise(SerialisationHelper.Serialise(config), new ServerConfiguration());
    }
}

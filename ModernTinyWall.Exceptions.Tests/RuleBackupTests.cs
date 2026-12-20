using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModernTinyWall.TinyWall;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ModernTinyWall.Exceptions.Tests;

[TestClass]
public sealed class RuleBackupTests
{
    [TestMethod]
    public async Task ExportWritesOnlySelectedPermanentRulesWithPolicyAndTags()
    {
        var client = new TinyWallExceptionStoreTests.FakeExceptionSettingsClient(MessageType.GET_SETTINGS);
        var selected = new FirewallExceptionV3(new ServiceSubject(@"C:\svc\host.exe", "Spooler"),
            new TcpUdpPolicy(true) { AllowedRemoteTcpConnectPorts = "443" }) { ChildProcessesInherit = true };
        var temporary = new FirewallExceptionV3(new ExecutableSubject(@"C:\temp.exe"), new UnrestrictedPolicy()) { Timer = AppExceptionTimer.FOR_1_HOUR };
        var unselected = new FirewallExceptionV3(new ExecutableSubject(@"C:\other.exe"), HardBlockPolicy.Instance);
        client.Config.ActiveProfile.AppExceptions.AddRange([selected, temporary, unselected]);
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.twrules");
        try
        {
            var result = await new TinyWallExceptionStore(client).ExportRuleBackupAsync([selected.Id, temporary.Id],
                new Dictionary<Guid, string> { [selected.Id] = "work, printing" }, path);

            Assert.IsTrue(result.Success, result.Message);
            Assert.AreEqual(1, result.ExportedCount);
            Assert.AreEqual(1, result.SkippedCount);
            var document = RuleBackup.Read(File.ReadAllBytes(path));
            Assert.AreEqual("Default", document.SourceProfile);
            var entry = document.Entries.Single();
            Assert.AreEqual("work, printing", entry.Tags);
            Assert.AreEqual(selected.Id, entry.Exception!.Id);
            Assert.IsTrue(entry.Exception.ChildProcessesInherit);
            Assert.AreEqual("Spooler", ((ServiceSubject)entry.Exception.Subject).ServiceName);
            Assert.AreEqual("443", ((TcpUdpPolicy)entry.Exception.Policy).AllowedRemoteTcpConnectPorts);
            Assert.IsFalse(client.SetConfigCalled);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void PreviewClassifiesAddsConflictsUnchangedAndInvalidEntries()
    {
        var profile = new ServerProfileConfiguration("Default");
        profile.AppExceptions.Add(new FirewallExceptionV3(new ExecutableSubject(@"C:\same.exe"), HardBlockPolicy.Instance));
        profile.AppExceptions.Add(new FirewallExceptionV3(new ExecutableSubject(@"C:\conflict.exe"), HardBlockPolicy.Instance));
        var document = RuleBackup.Read(CreateBackup(
            new FirewallExceptionV3(new ExecutableSubject(@"C:\new.exe"), new UnrestrictedPolicy()),
            new FirewallExceptionV3(new ExecutableSubject(@"C:\new.exe"), new UnrestrictedPolicy()),
            new FirewallExceptionV3(new ExecutableSubject(@"C:\same.exe"), HardBlockPolicy.Instance),
            new FirewallExceptionV3(new ExecutableSubject(@"C:\conflict.exe"), new UnrestrictedPolicy()),
            new FirewallExceptionV3(new ExecutableSubject(@"C:\temp.exe"), new UnrestrictedPolicy()) { Timer = AppExceptionTimer.FOR_5_MINUTES }));

        var plan = RuleBackup.Plan(profile, document.Entries);

        CollectionAssert.AreEqual(new[]
        {
            RuleImportAction.Add, RuleImportAction.Unchanged, RuleImportAction.Unchanged, RuleImportAction.Replace, RuleImportAction.Invalid
        }, plan.Select(item => item.Action).ToArray());
        StringAssert.Contains(plan[1].Reason, "Duplicate");
        StringAssert.Contains(plan[3].Reason, "Hard block");
        StringAssert.Contains(plan[4].Reason, "Temporary");
    }

    [TestMethod]
    public void ReadRejectsOtherFormatsAndNewerVersions()
    {
        Assert.ThrowsExactly<InvalidDataException>(() => RuleBackup.Read(Encoding.UTF8.GetBytes("{\"Service\":{}}")));
        Assert.ThrowsExactly<InvalidDataException>(() => RuleBackup.Read(Encoding.UTF8.GetBytes("not json")));
        var newer = Encoding.UTF8.GetString(CreateBackup()).Replace("\"formatVersion\": 1", "\"formatVersion\": 2");
        var exception = Assert.ThrowsExactly<InvalidDataException>(() => RuleBackup.Read(Encoding.UTF8.GetBytes(newer)));
        StringAssert.Contains(exception.Message, "newer");
    }

    [TestMethod]
    public void MalformedEntryIsReportedWithoutRejectingTheBackup()
    {
        var json = "{\"format\":\"ModernTinyWall.RuleBackup\",\"formatVersion\":1,\"entries\":[{\"exception\":{\"Subject\":{\"SubjectType\":99}}},42]}";

        var document = RuleBackup.Read(Encoding.UTF8.GetBytes(json));

        Assert.HasCount(2, document.Entries);
        Assert.IsTrue(document.Entries.All(entry => entry.Exception is null && entry.Error.Length > 0));
    }

    [TestMethod]
    public async Task ImportAddsOnlyNewRulesUnlessConflictsAreReplaced()
    {
        foreach (var replace in new[] { false, true })
        {
            var client = new TinyWallExceptionStoreTests.FakeExceptionSettingsClient(MessageType.GET_SETTINGS);
            var existing = new FirewallExceptionV3(new ExecutableSubject(@"C:\conflict.exe"), HardBlockPolicy.Instance);
            client.Config.ActiveProfile.AppExceptions.Add(existing);
            var added = new FirewallExceptionV3(new ExecutableSubject(@"C:\new.exe"), new UnrestrictedPolicy());
            var path = WriteTemporaryBackup(CreateBackup(
                [(added, "restored"), (new FirewallExceptionV3(new ExecutableSubject(@"C:\conflict.exe"), new UnrestrictedPolicy()), string.Empty)]));
            try
            {
                var store = new TinyWallExceptionStore(client);
                var preview = await store.PreviewRuleImportAsync(path);
                var result = await store.ApplyRuleImportAsync(preview, replace);

                Assert.IsTrue(result.Success, result.Message);
                var rules = client.Config.ActiveProfile.AppExceptions;
                Assert.HasCount(2, rules);
                Assert.AreEqual(added.Id, rules.Single(rule => ((ExecutableSubject)rule.Subject).ExecutablePath == @"C:\new.exe").Id);
                Assert.AreEqual("restored", result.Tags[added.Id]);
                var conflict = rules.Single(rule => ((ExecutableSubject)rule.Subject).ExecutablePath == @"C:\conflict.exe");
                if (replace)
                    Assert.IsInstanceOfType<UnrestrictedPolicy>(conflict.Policy);
                else
                    Assert.AreSame(existing, conflict);
            }
            finally
            {
                File.Delete(path);
            }
        }
    }

    [TestMethod]
    public async Task ImportRegeneratesIdentityWhenItIsAlreadyUsed()
    {
        var client = new TinyWallExceptionStoreTests.FakeExceptionSettingsClient(MessageType.GET_SETTINGS);
        var existing = new FirewallExceptionV3(new ExecutableSubject(@"C:\existing.exe"), HardBlockPolicy.Instance);
        client.Config.ActiveProfile.AppExceptions.Add(existing);
        var imported = new FirewallExceptionV3(new ExecutableSubject(@"C:\imported.exe"), HardBlockPolicy.Instance) { Id = existing.Id };
        var path = WriteTemporaryBackup(CreateBackup([(imported, "tag")]));
        try
        {
            var store = new TinyWallExceptionStore(client);
            var result = await store.ApplyRuleImportAsync(await store.PreviewRuleImportAsync(path), replaceConflicts: false);

            Assert.IsTrue(result.Success, result.Message);
            var added = client.Config.ActiveProfile.AppExceptions.Single(rule => rule != existing);
            Assert.AreNotEqual(existing.Id, added.Id);
            Assert.AreEqual("tag", result.Tags[added.Id]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public async Task ImportRefusesWhenRulesChangedAfterPreview()
    {
        var client = new TinyWallExceptionStoreTests.FakeExceptionSettingsClient(MessageType.GET_SETTINGS);
        var path = WriteTemporaryBackup(CreateBackup(new FirewallExceptionV3(new ExecutableSubject(@"C:\new.exe"), new UnrestrictedPolicy())));
        try
        {
            var store = new TinyWallExceptionStore(client);
            var preview = await store.PreviewRuleImportAsync(path);
            client.Config.ActiveProfile.AppExceptions.Add(new FirewallExceptionV3(new ExecutableSubject(@"C:\new.exe"), HardBlockPolicy.Instance));

            var result = await store.ApplyRuleImportAsync(preview, replaceConflicts: true);

            Assert.IsFalse(result.Success);
            StringAssert.Contains(result.Message, "Preview the import again");
            Assert.IsFalse(client.SetConfigCalled);
            Assert.HasCount(1, client.Config.ActiveProfile.AppExceptions);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static byte[] CreateBackup(params FirewallExceptionV3[] exceptions) =>
        CreateBackup(exceptions.Select(exception => (exception, string.Empty)).ToArray());

    private static byte[] CreateBackup((FirewallExceptionV3 Exception, string Tags)[] entries) =>
        RuleBackup.Write("Default", entries, DateTime.UtcNow);

    private static string WriteTemporaryBackup(byte[] content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.twrules");
        File.WriteAllBytes(path, content);
        return path;
    }
}

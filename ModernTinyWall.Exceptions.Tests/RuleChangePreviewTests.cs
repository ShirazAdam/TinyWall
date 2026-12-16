using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModernTinyWall.TinyWall;

namespace ModernTinyWall.Exceptions.Tests;

[TestClass]
public sealed class RuleChangePreviewTests
{
    [TestMethod]
    public void PreviewShowsDetailedScopeForAddedRuleList()
    {
        var before = new ServerConfiguration { ActiveProfileName = "Default" };
        var after = new ServerConfiguration { ActiveProfileName = "Default" };
        var subject = new ServiceSubject(@"C:\app.exe", "ExampleService");
        var exception = new FirewallExceptionV3(subject, new RuleListPolicy
        {
            Rules = [new RuleDef(Guid.Empty, "test", subject, RuleAction.Allow, RuleDirection.Out, Protocol.TCP, 0)
                { RemoteAddresses = "192.0.2.1", RemotePorts = "443" }]
        })
        {
            Timer = AppExceptionTimer.FOR_30_MINUTES,
            ChildProcessesInherit = true
        };
        after.ActiveProfile.AppExceptions.Add(exception);
        var text = RuleChangePreview.Describe(before, after);
        StringAssert.Contains(text, "ExampleService");
        StringAssert.Contains(text, @"C:\app.exe");
        StringAssert.Contains(text, "direction Out");
        StringAssert.Contains(text, "protocol TCP");
        StringAssert.Contains(text, "192.0.2.1");
        StringAssert.Contains(text, "443");
        StringAssert.Contains(text, "30 minutes");
        StringAssert.Contains(text, "Child processes inherit: yes");
    }

    [TestMethod]
    public void PreviewShowsBothSidesOfAReplacement()
    {
        var before = new ServerConfiguration { ActiveProfileName = "Default" };
        var after = new ServerConfiguration { ActiveProfileName = "Default" };
        var id = Guid.NewGuid();
        before.ActiveProfile.AppExceptions.Add(new FirewallExceptionV3(new ExecutableSubject(@"C:\app.exe"), HardBlockPolicy.Instance) { Id = id });
        after.ActiveProfile.AppExceptions.Add(new FirewallExceptionV3(new ExecutableSubject(@"C:\app.exe"), new TcpUdpPolicy(true)) { Id = id });
        var text = RuleChangePreview.Describe(before, after);
        StringAssert.Contains(text, "Before:");
        StringAssert.Contains(text, "After:");
        StringAssert.Contains(text, "Block inbound and outbound");
        StringAssert.Contains(text, "Outbound remote TCP ports: *");
        StringAssert.Contains(text, "Inbound local TCP ports: *");
    }
}

using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModernTinyWall.TinyWall;

namespace ModernTinyWall.Exceptions.Tests;

[TestClass]
public sealed class FirewallPromptRulePreviewTests
{
    [TestMethod]
    public void DestinationPreviewStatesProtocolPortAndExpiry()
    {
        var entry = new FirewallLogEntry { AppPath = @"C:\app.exe", RemoteIp = "192.0.2.1", RemotePort = 443, Protocol = Protocol.TCP };
        var text = FirewallPromptRulePreview.Describe(entry, FirewallPromptDecision.AllowOnce, AppExceptionTimer.FOR_30_MINUTES);
        StringAssert.Contains(text, @"C:\app.exe");
        StringAssert.Contains(text, "outbound TCP to 192.0.2.1, 443");
        StringAssert.Contains(text, "30 minutes");
    }

    [TestMethod]
    public void BroadAndMissingPortScopesAreExplicit()
    {
        var entry = new FirewallLogEntry { AppPath = @"C:\app.exe", RemoteIp = "192.0.2.1", Protocol = Protocol.UDP };
        var broad = FirewallPromptRulePreview.Describe(entry, FirewallPromptDecision.DenyAlways, AppExceptionTimer.FOR_5_MINUTES);
        StringAssert.Contains(broad, "inbound and outbound");
        StringAssert.Contains(broad, "any destination");
        var specific = FirewallPromptRulePreview.Describe(entry, FirewallPromptDecision.AllowDestinationAlways, AppExceptionTimer.FOR_5_MINUTES);
        StringAssert.Contains(specific, "any port");
        StringAssert.Contains(specific, "hard blocks");
        StringAssert.Contains(specific, "permanent");
    }

    [TestMethod]
    public void LongDurationUsesTheActualServiceTimerValue()
    {
        var text = FirewallPromptRulePreview.Describe(new FirewallLogEntry(), FirewallPromptDecision.AllowOnce, AppExceptionTimer.FOR_24_HOURS);
        StringAssert.Contains(text, "19 hours");
    }
}

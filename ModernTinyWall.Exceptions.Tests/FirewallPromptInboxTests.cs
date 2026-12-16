using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModernTinyWall.Services;
using ModernTinyWall.TinyWall;

namespace ModernTinyWall.Exceptions.Tests;

[TestClass]
public sealed class FirewallPromptInboxTests
{
    private static FirewallLogEntry Entry(string path = @"C:\app.exe", ulong pending = 0) =>
        new() { AppPath = path, RemoteIp = "192.0.2.1", RemotePort = 443, Protocol = Protocol.TCP,
            Timestamp = new DateTime(2026, 12, 16, 12, 0, 0), PendingConnectionId = pending };

    [TestMethod]
    public void GroupsByApplicationAndDestinationAndRetainsPendingSeparately()
    {
        var inbox = new FirewallPromptInbox();
        var now = DateTime.UtcNow;
        var first = Entry();
        Assert.AreEqual(InboxAddResult.Prompt, inbox.Record(first, now));
        Assert.AreEqual(InboxAddResult.Grouped, inbox.Record(Entry(@"c:\APP.exe"), now.AddMinutes(1)));
        Assert.AreEqual(InboxAddResult.Prompt, inbox.Record(Entry(pending: 1), now));
        Assert.AreEqual(InboxAddResult.Grouped, inbox.Record(Entry(pending: 2), now));
        Assert.AreEqual(InboxAddResult.Prompt, inbox.Record(Entry(@"C:\other.exe"), now));
        var group = inbox.Snapshot().Single(item => item.Application == first.AppPath);
        Assert.AreEqual(4, group.Count);
        CollectionAssert.AreEqual(new ulong[] { 1, 2 }, group.Entries.Where(item => item.PendingConnectionId != 0).Select(item => item.PendingConnectionId).ToArray());
    }

    [TestMethod]
    public void ManualReviewCannotReleaseAnotherActivePrompt()
    {
        var inbox = new FirewallPromptInbox();
        var now = DateTime.UtcNow;
        var first = Entry();
        inbox.Record(first, now);
        inbox.PromptFinished(inbox.Snapshot()[0].Entries[0], now);
        Assert.AreEqual(InboxAddResult.Grouped, inbox.Record(Entry(), now.AddMinutes(1)));
        inbox.PromptFinished(first, now.AddMinutes(1));
        Assert.AreEqual(InboxAddResult.Grouped, inbox.Record(Entry(), now.AddMinutes(1).AddSeconds(29)));
        Assert.AreEqual(InboxAddResult.Prompt, inbox.Record(Entry(), now.AddMinutes(1).AddSeconds(30)));
    }

    [TestMethod]
    public void ConcurrentGroupingIsBoundedAndClearDoesNotReleaseActivePrompt()
    {
        var inbox = new FirewallPromptInbox();
        var now = DateTime.UtcNow;
        var first = Entry();
        inbox.Record(first, now);
        Parallel.For(0, 200, _ => inbox.Record(Entry(), now));
        Assert.AreEqual(128, inbox.Snapshot()[0].Count);
        Assert.AreEqual(InboxAddResult.Full, inbox.Record(Entry(), now));
        inbox.Clear();
        Assert.AreEqual(InboxAddResult.Grouped, inbox.Record(Entry(), now));
        inbox.PromptFinished(first, now);
        Assert.AreEqual(InboxAddResult.Grouped, inbox.Record(Entry(), now));
    }

    [TestMethod]
    public void ReviewSkipsExpiredOrUnavailablePendingRequests()
    {
        var inbox = new FirewallPromptInbox();
        var now = DateTime.UtcNow;
        inbox.Record(Entry(pending: 1), now);
        inbox.Record(Entry(pending: 2), now);
        var group = inbox.Snapshot()[0];
        Assert.AreEqual(2UL, FirewallPromptInbox.FindReview(group, id => id == 2)!.PendingConnectionId);
        Assert.IsNull(FirewallPromptInbox.FindReview(group, _ => false));
        inbox.Record(Entry(), now);
        Assert.AreEqual(0UL, FirewallPromptInbox.FindReview(inbox.Snapshot()[0], _ => false)!.PendingConnectionId);
    }
}

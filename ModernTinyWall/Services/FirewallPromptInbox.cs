using ModernTinyWall.TinyWall;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ModernTinyWall.Services;

internal enum InboxAddResult { Prompt, Grouped, Full }

internal sealed record PromptInboxGroup(string Key, string Application, string Destination, int Count,
    DateTime FirstSeen, DateTime LastSeen, IReadOnlyList<FirewallLogEntry> Entries)
{
    public string Summary => $"{Application} -> {Destination} ({Count} records, " +
        $"{Entries.Count(entry => entry.PendingConnectionId != 0)} pending requests recorded; last {LastSeen.ToLocalTime():g})";
}

internal sealed class FirewallPromptInbox
{
    private const int MaximumGroups = 128;
    private const int MaximumEntriesPerGroup = 128;
    private readonly object _gate = new();
    private readonly Dictionary<string, Group> _groups = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FirewallLogEntry> _activePrompts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _lastPrompt = new(StringComparer.OrdinalIgnoreCase);

    private sealed class Group
    {
        public required string Application { get; init; }
        public required string Destination { get; init; }
        public List<FirewallLogEntry> Entries { get; } = [];
    }

    private static string Key(FirewallLogEntry entry) =>
        string.Join("\0", entry.AppPath, entry.Protocol, entry.RemoteIp, entry.RemotePort);

    private static string PromptKey(FirewallLogEntry entry) =>
        $"{Key(entry)}\0{(entry.PendingConnectionId == 0 ? "observed" : "pending")}";

    public InboxAddResult Record(FirewallLogEntry entry, DateTime now)
    {
        lock (_gate)
        {
            var key = Key(entry);
            if (!_groups.TryGetValue(key, out var group))
            {
                if (_groups.Count == MaximumGroups)
                    return InboxAddResult.Full;
                group = new Group
                {
                    Application = entry.AppPath ?? "Unknown application",
                    Destination = $"{entry.Protocol} {entry.RemoteIp}:{entry.RemotePort}"
                };
                _groups.Add(key, group);
            }
            if (group.Entries.Count == MaximumEntriesPerGroup)
                return InboxAddResult.Full;
            group.Entries.Add(entry with { });
            var promptKey = PromptKey(entry);
            if (_activePrompts.ContainsKey(promptKey) ||
                (_lastPrompt.TryGetValue(promptKey, out var last) && now - last < TimeSpan.FromSeconds(30)))
                return InboxAddResult.Grouped;
            _activePrompts.Add(promptKey, entry);
            return InboxAddResult.Prompt;
        }
    }

    public void PromptFinished(FirewallLogEntry entry, DateTime now)
    {
        lock (_gate)
        {
            var key = PromptKey(entry);
            if (_activePrompts.TryGetValue(key, out var active) && ReferenceEquals(active, entry))
            {
                _activePrompts.Remove(key);
                _lastPrompt[key] = now;
            }
        }
    }

    public IReadOnlyList<PromptInboxGroup> Snapshot()
    {
        lock (_gate)
            return _groups.Select(pair => new PromptInboxGroup(pair.Key, pair.Value.Application,
                pair.Value.Destination, pair.Value.Entries.Count, pair.Value.Entries[0].Timestamp,
                pair.Value.Entries[^1].Timestamp, pair.Value.Entries.Select(entry => entry with { }).ToArray()))
                .OrderByDescending(group => group.LastSeen).ToArray();
    }

    public static FirewallLogEntry? FindReview(PromptInboxGroup group, Func<ulong, bool> isPending) =>
        group.Entries.FirstOrDefault(entry => entry.PendingConnectionId != 0 && isPending(entry.PendingConnectionId))
        ?? group.Entries.LastOrDefault(entry => entry.PendingConnectionId == 0);

    public void Clear()
    {
        lock (_gate)
        {
            _groups.Clear();
            _lastPrompt.Clear();
        }
    }
}

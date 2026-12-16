using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using ModernTinyWall.TinyWall;

namespace ModernTinyWall.Exceptions;

public interface IRuleChangeReviewer
{
    bool Confirm(string preview);
}

public sealed record RuleChangeRecord(Guid Id, DateTimeOffset Time, string Summary, string Status, bool CanUndo = false, string UndoAvailability = "")
{
    public string Label => $"{Time.LocalDateTime:g} - {Status}{(CanUndo ? " (undo available)" : "")} - {Summary.Split('\n').FirstOrDefault(line => line.StartsWith("Add:") || line.StartsWith("Remove:") || line.StartsWith("After:")) ?? "Rule change"}";
}

internal sealed record RuleChangeCandidate(RuleChangeRecord Record, byte[] Before, byte[] After, Guid Changeset);

internal sealed class RuleChangeHistory
{
    private const int Limit = 100;
    private readonly string _path;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private sealed class Entry
    {
        public Entry() { }
        public Guid Id { get; set; }
        public DateTimeOffset Time { get; set; }
        public string Summary { get; set; } = "";
        public string Status { get; set; } = "";
        public byte[] Before { get; set; } = [];
        public byte[] After { get; set; } = [];
        public Guid AfterChangeset { get; set; }
    }

    internal RuleChangeHistory(string path) => _path = path;

    private T Locked<T>(Func<List<Entry>, T> action, bool write)
    {
        var directory = Path.GetDirectoryName(_path);
        if (string.IsNullOrWhiteSpace(directory))
            throw new InvalidOperationException("The rule history path must have a directory.");
        Directory.CreateDirectory(directory);
        using var guard = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var entries = File.Exists(_path)
            ? JsonSerializer.Deserialize<List<Entry>>(File.ReadAllBytes(_path), Options)
                ?? throw new InvalidDataException("Rule change history is empty or invalid.")
            : [];
        var result = action(entries);
        if (write)
        {
            var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    JsonSerializer.Serialize(stream, entries, Options);
                    stream.Flush(true);
                }
                File.Move(temporary, _path, true);
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }
        return result;
    }

    internal Guid Begin(byte[] before, string summary) => Locked(entries =>
    {
        while (entries.Count >= Limit)
        {
            var oldest = entries.FindIndex(entry => entry.Status is not ("Preparing" or "Undo in progress" or "Outcome unknown" or "Undo outcome unknown"));
            if (oldest < 0)
                throw new InvalidOperationException("Rule history is full of unresolved changes.");
            entries.RemoveAt(oldest);
        }
        var id = Guid.NewGuid();
        entries.Add(new Entry { Id = id, Time = DateTimeOffset.Now, Summary = summary, Status = "Preparing", Before = before });
        return id;
    }, true);

    internal void Complete(Guid id, string status, Guid afterChangeset = default, byte[]? after = null) =>
        Locked(entries =>
        {
            var entry = entries.Single(item => item.Id == id && item.Status == "Preparing");
            entry.Status = status;
            entry.AfterChangeset = afterChangeset;
            entry.After = after ?? [];
            return true;
        }, true);

    internal IReadOnlyList<RuleChangeCandidate> Read() => Locked<IReadOnlyList<RuleChangeCandidate>>(entries =>
        entries.AsEnumerable().Reverse().Select(entry => new RuleChangeCandidate(
            new RuleChangeRecord(entry.Id, entry.Time, entry.Summary, entry.Status),
            entry.Before, entry.After, entry.AfterChangeset)).ToArray(), false);

    internal (byte[] Before, byte[] After, Guid Changeset) StartUndo(Guid id) => Locked(entries =>
    {
        var entry = entries.SingleOrDefault(item => item.Id == id);
        if (entry is null || entry.Status != "Applied" || entry.AfterChangeset == Guid.Empty || entry.After.Length == 0)
            throw new InvalidOperationException("This change cannot be safely undone.");
        entry.Status = "Undo in progress";
        return (entry.Before, entry.After, entry.AfterChangeset);
    }, true);

    internal void FinishUndo(Guid id, string status) => Locked(entries =>
    {
        var entry = entries.Single(item => item.Id == id && item.Status == "Undo in progress");
        entry.Status = status;
        return true;
    }, true);
}

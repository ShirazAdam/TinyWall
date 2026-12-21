using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ModernTinyWall.Services;

internal sealed record ProfileChangeRecord(Guid Id, DateTimeOffset Time, string Summary, string Status, string Kind)
{
    public bool IsApplied => Status == ProfileChangeHistory.Applied;

    public string Label => $"{Time.LocalDateTime:g} - {Kind} - {Status} - {Summary.Split('\n').FirstOrDefault() ?? string.Empty}";
}

/// <summary>
/// Records profile changes with the complete service settings before and after, so a change can be undone only while the
/// service still holds exactly the settings it produced. It follows the same states as Rule change history.
/// </summary>
internal sealed class ProfileChangeHistory
{
    public const string Preparing = "Preparing";
    public const string Applied = "Applied";
    public const string AppliedNoUndo = "Applied; undo unavailable";
    public const string NotApplied = "Not applied";
    public const string OutcomeUnknown = "Outcome unknown";
    public const string UndoInProgress = "Undo in progress";
    public const string Undone = "Undone";
    public const string Conflict = "Conflict";
    public const string UndoOutcomeUnknown = "Undo outcome unknown";

    private const int Limit = 50;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly string _path;

    public ProfileChangeHistory(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = path;
    }

    private sealed class Entry
    {
        public Guid Id { get; set; }
        public DateTimeOffset Time { get; set; }
        public string Kind { get; set; } = "";
        public string Summary { get; set; } = "";
        public string Status { get; set; } = "";
        public byte[] Before { get; set; } = [];
        public byte[] After { get; set; } = [];
        public Guid AfterChangeset { get; set; }
    }

    private T Locked<T>(Func<List<Entry>, T> action, bool write)
    {
        var directory = Path.GetDirectoryName(_path);
        if (string.IsNullOrWhiteSpace(directory))
            throw new InvalidOperationException("The profile history path must have a directory.");
        Directory.CreateDirectory(directory);
        using var guard = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var entries = File.Exists(_path)
            ? JsonSerializer.Deserialize<List<Entry>>(File.ReadAllBytes(_path), Options)
                ?? throw new InvalidDataException("Profile change history is empty or invalid.")
            : [];
        var result = action(entries);
        if (!write)
            return result;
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

        return result;
    }

    public Guid Begin(string kind, byte[] before, string summary) => Locked(entries =>
    {
        while (entries.Count >= Limit)
        {
            var oldest = entries.FindIndex(entry => entry.Status is not (Preparing or UndoInProgress or OutcomeUnknown or UndoOutcomeUnknown));
            if (oldest < 0)
                throw new InvalidOperationException("Profile change history is full of unresolved changes.");
            entries.RemoveAt(oldest);
        }

        var id = Guid.NewGuid();
        entries.Add(new Entry { Id = id, Time = DateTimeOffset.Now, Kind = kind, Summary = summary, Status = Preparing, Before = before });
        return id;
    }, true);

    public void Complete(Guid id, string status, Guid afterChangeset = default, byte[]? after = null) => Locked(entries =>
    {
        var entry = entries.Single(item => item.Id == id && item.Status == Preparing);
        entry.Status = status;
        entry.AfterChangeset = afterChangeset;
        entry.After = after ?? [];
        return true;
    }, true);

    public IReadOnlyList<ProfileChangeRecord> Read() => Locked<IReadOnlyList<ProfileChangeRecord>>(entries =>
        entries.AsEnumerable().Reverse().Select(entry => new ProfileChangeRecord(entry.Id, entry.Time, entry.Summary, entry.Status, entry.Kind)).ToArray(),
        false);

    /// <summary>Returns the saved settings of an applied change without claiming it, for previewing an undo.</summary>
    public (byte[] Before, byte[] After, Guid Changeset, DateTimeOffset Time) Peek(Guid id) => Locked(entries =>
    {
        var entry = entries.SingleOrDefault(item => item.Id == id);
        if (entry is not { Status: Applied } || entry.AfterChangeset == Guid.Empty || entry.After.Length == 0)
            throw new InvalidOperationException("This change cannot be safely undone.");
        return (entry.Before, entry.After, entry.AfterChangeset, entry.Time);
    }, false);

    public (byte[] Before, byte[] After, Guid Changeset, DateTimeOffset Time) StartUndo(Guid id) => Locked(entries =>
    {
        var entry = entries.SingleOrDefault(item => item.Id == id);
        if (entry is not { Status: Applied } || entry.AfterChangeset == Guid.Empty || entry.After.Length == 0)
            throw new InvalidOperationException("This change cannot be safely undone.");
        entry.Status = UndoInProgress;
        return (entry.Before, entry.After, entry.AfterChangeset, entry.Time);
    }, true);

    public void FinishUndo(Guid id, string status) => Locked(entries =>
    {
        var entry = entries.Single(item => item.Id == id && item.Status == UndoInProgress);
        entry.Status = status;
        return true;
    }, true);
}

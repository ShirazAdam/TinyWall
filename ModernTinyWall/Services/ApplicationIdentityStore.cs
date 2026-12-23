using ModernTinyWall.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ModernTinyWall.Services;

/// <summary>
/// Keeps, on this PC only, the identity last accepted for each executable path that has an application exception. It is
/// bounded, pruned when no exception refers to a path any more, and can be cleared at any time.
/// </summary>
internal sealed class ApplicationIdentityStore
{
    internal const int MaximumRecords = 200;
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };
    private readonly string _path;
    private readonly object _lock = new();

    public ApplicationIdentityStore()
        : this(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModernTinyWall", "application-identities.json"))
    {
    }

    internal ApplicationIdentityStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = path;
    }

    public IReadOnlyList<ApplicationIdentityRecord> Read() => Locked(records => records.ToArray(), false);

    /// <summary>Evaluates a reading for one path and saves the outcome. A failed reading without a baseline saves nothing.</summary>
    public ApplicationCheckResult Apply(string path, ApplicationIdentityReading reading, DateTimeOffset now) => Locked(records =>
    {
        var index = records.FindIndex(record => string.Equals(record.Path, path, StringComparison.OrdinalIgnoreCase));
        var result = ApplicationChangeEvaluator.Evaluate(index < 0 ? null : records[index], path, reading, now);
        if (result.Record is { } updated)
        {
            if (index < 0)
                records.Add(updated);
            else
                records[index] = updated;
            Bound(records);
        }
        return result;
    }, true);

    /// <summary>Removes identities for paths that no application exception refers to any more.</summary>
    public int Prune(IReadOnlySet<string> eligiblePaths)
    {
        ArgumentNullException.ThrowIfNull(eligiblePaths);
        return Locked(records => records.RemoveAll(record => !eligiblePaths.Contains(record.Path)), true);
    }

    public bool MarkReviewed(string path, ExecutableIdentity? reviewedPending, DateTimeOffset now) => Locked(records =>
    {
        var index = records.FindIndex(record => string.Equals(record.Path, path, StringComparison.OrdinalIgnoreCase));
        if (index < 0 || ApplicationChangeEvaluator.MarkReviewed(records[index], reviewedPending, now) is not { } reviewed)
            return false;
        records[index] = reviewed;
        return true;
    }, true);

    public void Clear()
    {
        lock (_lock)
        {
            if (File.Exists(_path))
                File.Delete(_path);
            try
            {
                File.Delete(_path + ".lock");
            }
            catch (IOException)
            {
            }
        }
    }

    private static void Bound(List<ApplicationIdentityRecord> records)
    {
        if (records.Count <= MaximumRecords)
            return;
        // Keep records awaiting review where possible; otherwise drop the least recently checked.
        var drop = records.OrderBy(record => record.NeedsReview).ThenBy(record => record.LastCheckedAt)
            .Take(records.Count - MaximumRecords).ToHashSet();
        records.RemoveAll(drop.Contains);
    }

    private T Locked<T>(Func<List<ApplicationIdentityRecord>, T> action, bool write)
    {
        lock (_lock)
        {
            var directory = System.IO.Path.GetDirectoryName(_path);
            if (string.IsNullOrWhiteSpace(directory))
                throw new InvalidOperationException("The application identity path must have a directory.");
            Directory.CreateDirectory(directory);
            using var guard = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var records = File.Exists(_path)
                ? JsonSerializer.Deserialize<List<ApplicationIdentityRecord>>(File.ReadAllBytes(_path), Options)
                    ?? throw new InvalidDataException("The retained application identities are empty or invalid.")
                : [];
            if (records.Any(record => record is null || string.IsNullOrWhiteSpace(record.Path) || record.Baseline is null
                || string.IsNullOrWhiteSpace(record.Baseline.Sha256)))
                throw new InvalidDataException("The retained application identities are invalid. Clear them to start again.");
            var result = action(records);
            if (!write)
                return result;
            var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    JsonSerializer.Serialize(stream, records, Options);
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
    }
}

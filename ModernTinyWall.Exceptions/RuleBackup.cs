using ModernTinyWall.TinyWall;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ModernTinyWall.Exceptions;

public enum RuleImportAction
{
    Add,
    Replace,
    Unchanged,
    Invalid
}

public sealed record RuleImportItem(int Index, string Name, string SubjectType, string Details, string Policy,
    RuleImportAction Action, string Reason, string Tags)
{
    public string Label => $"{Action switch
    {
        RuleImportAction.Add => "Add",
        RuleImportAction.Replace => "Conflict",
        RuleImportAction.Unchanged => "Skip",
        _ => "Invalid"
    }}: {Name} ({SubjectType}, {Policy})";
}

public sealed record RuleImportPreview(string SourceProfile, DateTime? CreatedUtc, IReadOnlyList<RuleImportItem> Items)
{
    internal IReadOnlyList<RuleBackupEntry> Entries { get; init; } = [];
    internal Guid Changeset { get; init; }
    internal string Baseline { get; init; } = string.Empty;

    public int AddCount => Items.Count(item => item.Action == RuleImportAction.Add);
    public int ConflictCount => Items.Count(item => item.Action == RuleImportAction.Replace);
    public int UnchangedCount => Items.Count(item => item.Action == RuleImportAction.Unchanged);
    public int InvalidCount => Items.Count(item => item.Action == RuleImportAction.Invalid);

    public string Describe(bool replaceConflicts)
    {
        var builder = new StringBuilder();
        builder.Append(CultureInfo.InvariantCulture, $"Backup from profile \"{SourceProfile}\"");
        if (CreatedUtc is { } created)
            builder.Append(CultureInfo.InvariantCulture, $", created {created.ToLocalTime():yyyy/MM/dd HH:mm}");
        builder.AppendLine(".");
        builder.AppendLine(CultureInfo.InvariantCulture, $"{AddCount} to add, {ConflictCount} conflicting ({(replaceConflicts ? "will replace existing rules" : "will be skipped")}), {UnchangedCount} already present or duplicated, {InvalidCount} invalid.");
        builder.AppendLine("Rules are imported into the active profile. Tags are restored only for rules the service confirms after import.");
        foreach (var item in Items)
        {
            builder.AppendLine();
            builder.AppendLine(item.Label);
            if (item.Details.Length > 0)
                builder.AppendLine(item.Details);
            if (item.Reason.Length > 0)
                builder.AppendLine(item.Reason);
            if (item.Tags.Length > 0)
                builder.AppendLine(CultureInfo.InvariantCulture, $"Tags: {item.Tags}");
        }
        return builder.ToString();
    }
}

public sealed record RuleBackupExportResult(bool Success, string Message, int ExportedCount = 0, int SkippedCount = 0);

public sealed record RuleImportResult(bool Success, string Message, IReadOnlyDictionary<Guid, string> Tags, bool HasWarning = false);

internal sealed record RuleBackupEntry(FirewallExceptionV3? Exception, string Tags, string Error);

internal sealed record RuleBackupDocument(string SourceProfile, DateTime? CreatedUtc, IReadOnlyList<RuleBackupEntry> Entries);

/// <summary>
/// Modern TinyWall's selective rule backup format. Each entry stores the service's own exception JSON,
/// so subject, policy and child-process inheritance round-trip exactly; local tags are stored alongside.
/// </summary>
internal static class RuleBackup
{
    public const string FormatName = "ModernTinyWall.RuleBackup";
    public const int FormatVersion = 1;
    public const long MaxFileBytes = 16 * 1024 * 1024;
    public const int MaxEntries = 10_000;

    public static byte[] Write(string sourceProfile, IEnumerable<(FirewallExceptionV3 Exception, string Tags)> entries, DateTime createdUtc)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("format", FormatName);
            writer.WriteNumber("formatVersion", FormatVersion);
            writer.WriteString("createdUtc", createdUtc.ToUniversalTime());
            writer.WriteString("sourceProfile", sourceProfile);
            writer.WriteStartArray("entries");
            foreach (var (exception, tags) in entries)
            {
                writer.WriteStartObject();
                if (!string.IsNullOrWhiteSpace(tags))
                    writer.WriteString("tags", tags);
                writer.WritePropertyName("exception");
                writer.WriteRawValue(SerialisationHelper.Serialise(exception));
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    public static RuleBackupDocument Read(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.Length > MaxFileBytes)
            throw new InvalidDataException("The rule backup is too large.");

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(content, new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"The file is not a Modern TinyWall rule backup: {ex.Message}", ex);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.String
                || format.GetString() != FormatName)
                throw new InvalidDataException("The file is not a Modern TinyWall rule backup. Use Settings import for full TinyWall settings files.");
            if (!root.TryGetProperty("formatVersion", out var version) || !version.TryGetInt32(out var versionNumber) || versionNumber < 1)
                throw new InvalidDataException("The rule backup has no valid format version.");
            if (versionNumber > FormatVersion)
                throw new InvalidDataException("The rule backup was created by a newer version of Modern TinyWall.");
            if (!root.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("The rule backup contains no entry list.");
            if (entries.GetArrayLength() > MaxEntries)
                throw new InvalidDataException($"The rule backup contains more than {MaxEntries} entries.");

            var profile = root.TryGetProperty("sourceProfile", out var profileElement) && profileElement.ValueKind == JsonValueKind.String
                ? profileElement.GetString() ?? string.Empty : string.Empty;
            DateTime? created = root.TryGetProperty("createdUtc", out var createdElement)
                && createdElement.ValueKind == JsonValueKind.String && createdElement.TryGetDateTime(out var createdValue)
                ? createdValue.ToUniversalTime() : null;

            return new RuleBackupDocument(profile, created, [.. entries.EnumerateArray().Select(ReadEntry)]);
        }
    }

    private static RuleBackupEntry ReadEntry(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return new RuleBackupEntry(null, string.Empty, "The entry is not a JSON object.");

        var tags = element.TryGetProperty("tags", out var tagsElement) && tagsElement.ValueKind == JsonValueKind.String
            ? NormaliseTags(tagsElement.GetString() ?? string.Empty) : string.Empty;
        if (!element.TryGetProperty("exception", out var exceptionElement) || exceptionElement.ValueKind != JsonValueKind.Object)
            return new RuleBackupEntry(null, tags, "The entry contains no exception.");

        FirewallExceptionV3 exception;
        try
        {
            exception = SerialisationHelper.Deserialise(Encoding.UTF8.GetBytes(exceptionElement.GetRawText()), FirewallExceptionV3.Default);
        }
        catch (Exception ex)
        {
            return new RuleBackupEntry(null, tags, $"The exception could not be read: {ex.Message}");
        }

        var error = Validate(exception);
        return new RuleBackupEntry(error.Length == 0 ? exception : null, tags, error);
    }

    private static string Validate(FirewallExceptionV3 exception)
    {
        if (exception.Subject is null)
            return "The exception has no subject.";
        if (exception.Policy is null)
            return "The exception has no policy.";
        if (exception.Timer != AppExceptionTimer.Permanent)
            return "Temporary allowances are not imported because their expiry cannot be carried over.";
        return exception.Subject switch
        {
            ServiceSubject service when string.IsNullOrWhiteSpace(service.ExecutablePath) || string.IsNullOrWhiteSpace(service.ServiceName) =>
                "The service rule has no executable path or service name.",
            ExecutableSubject executable when string.IsNullOrWhiteSpace(executable.ExecutablePath) => "The executable rule has no path.",
            AppContainerSubject package when string.IsNullOrWhiteSpace(package.Sid) => "The package rule has no package SID.",
            GlobalSubject or ExecutableSubject or AppContainerSubject => string.Empty,
            _ => "The exception subject type is not supported."
        };
    }

    public static string NormaliseTags(string tags)
    {
        var normalised = string.Join(", ", tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase));
        return normalised.Length > 200 ? string.Empty : normalised;
    }

    public static IReadOnlyList<RuleImportItem> Plan(ServerProfileConfiguration profile, IReadOnlyList<RuleBackupEntry> entries)
    {
        var existing = profile.AppExceptions.Where(item => item.Subject is not null && item.Policy is not null)
            .Select(item => (Exception: item, Fingerprint: Fingerprint(item))).ToArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var items = new List<RuleImportItem>(entries.Count);
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            if (entry.Exception is not { } exception)
            {
                items.Add(new RuleImportItem(index, $"Entry {index + 1}", "Unknown", string.Empty, "Unknown", RuleImportAction.Invalid, entry.Error, entry.Tags));
                continue;
            }

            var (name, subjectType, details) = Describe(exception.Subject);
            var policy = ExceptionDescriptor.DescribePolicy(exception.Policy);
            var fingerprint = Fingerprint(exception);
            var sameSubject = existing.Where(item => SameSubject(item.Exception.Subject, exception.Subject)).ToArray();
            var (action, reason) = sameSubject.Any(item => item.Fingerprint == fingerprint)
                ? (RuleImportAction.Unchanged, "An identical rule already exists.")
                : !seen.Add(fingerprint)
                    ? (RuleImportAction.Unchanged, "Duplicate of an earlier entry in this backup.")
                    : sameSubject.Length > 0
                        ? (RuleImportAction.Replace, $"Conflicts with {sameSubject.Length} existing rule{(sameSubject.Length == 1 ? string.Empty : "s")} for this subject ({string.Join("; ", sameSubject.Select(item => ExceptionDescriptor.DescribePolicy(item.Exception.Policy)).Distinct())}). Imported only if you choose to replace conflicts.")
                        : (RuleImportAction.Add, string.Empty);
            items.Add(new RuleImportItem(index, name, subjectType, details, policy, action, reason, entry.Tags));
        }
        return items;
    }

    public static Dictionary<Guid, string> Apply(ServerConfiguration config, IReadOnlyList<RuleBackupEntry> entries,
        IReadOnlyList<RuleImportItem> plan, bool replaceConflicts)
    {
        var profile = config.ActiveProfile;
        var selected = plan.Where(item => item.Action == RuleImportAction.Add || (replaceConflicts && item.Action == RuleImportAction.Replace))
            .Select(item => entries[item.Index]).ToArray();

        if (replaceConflicts)
        {
            foreach (var conflict in plan.Where(item => item.Action == RuleImportAction.Replace).Select(item => entries[item.Index].Exception!))
            {
                var keep = entries.Where(entry => entry.Exception is { } candidate && SameSubject(candidate.Subject, conflict.Subject))
                    .Select(entry => Fingerprint(entry.Exception!)).ToHashSet(StringComparer.Ordinal);
                profile.AppExceptions.RemoveAll(item => SameSubject(item.Subject, conflict.Subject) && !keep.Contains(Fingerprint(item)));
            }
        }

        var usedIds = config.Profiles.Append(profile).SelectMany(item => item.AppExceptions).Select(item => item.Id).ToHashSet();
        var tags = new Dictionary<Guid, string>();
        foreach (var entry in selected)
        {
            var copy = SerialisationHelper.Deserialise(SerialisationHelper.Serialise(entry.Exception!), FirewallExceptionV3.Default);
            if (copy.Id == Guid.Empty || usedIds.Contains(copy.Id))
                copy.RegenerateId();
            usedIds.Add(copy.Id);
            if (copy.CreationDate == default)
                copy.CreationDate = DateTime.Now;
            profile.AppExceptions.Add(copy);
            if (entry.Tags.Length > 0)
                tags[copy.Id] = entry.Tags;
        }
        return tags;
    }

    public static string Baseline(ServerProfileConfiguration profile)
    {
        var builder = new StringBuilder();
        foreach (var exception in profile.AppExceptions)
            builder.Append(Convert.ToBase64String(SerialisationHelper.Serialise(exception))).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }

    internal static string Fingerprint(FirewallExceptionV3 exception)
    {
        var copy = SerialisationHelper.Deserialise(SerialisationHelper.Serialise(exception), FirewallExceptionV3.Default);
        copy.Id = Guid.Empty;
        copy.CreationDate = default;
        return Encoding.UTF8.GetString(SerialisationHelper.Serialise(copy));
    }

    private static bool SameSubject(ExceptionSubject? left, ExceptionSubject? right) =>
        left is not null && right is not null && left.SubjectType == right.SubjectType && left.Equals(right);

    private static (string Name, string SubjectType, string Details) Describe(ExceptionSubject subject)
    {
        var described = ExceptionDescriptor.DescribeSubject(subject);
        return subject is ServiceSubject service
            ? ($"{service.ServiceName} ({described.Name})", "Service", described.Details)
            : described;
    }
}

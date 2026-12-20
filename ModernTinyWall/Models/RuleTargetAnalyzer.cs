using System;
using System.IO;
using System.Linq;
using System.Security;

namespace ModernTinyWall.Models;

internal enum RuleTargetStatus
{
    NotChecked,
    Present,
    NotFound,
    CannotVerify
}

internal sealed record RuleTargetCheck(RuleTargetStatus Status, string Reason)
{
    public static RuleTargetCheck NotChecked { get; } = new(RuleTargetStatus.NotChecked, string.Empty);
}

internal interface IRuleTargetFileSystem
{
    DriveType GetDriveType(string root);
    bool IsReady(string root);
    bool FileExists(string path);
    bool DirectoryExists(string path);
    bool HasEntry(string directory, string name);
}

internal sealed class RuleTargetFileSystem : IRuleTargetFileSystem
{
    public static RuleTargetFileSystem Instance { get; } = new();

    public DriveType GetDriveType(string root) => new DriveInfo(root).DriveType;
    public bool IsReady(string root) => new DriveInfo(root).IsReady;
    public bool FileExists(string path) => File.Exists(path);
    public bool DirectoryExists(string path) => Directory.Exists(path);
    public bool HasEntry(string directory, string name) => Directory.EnumerateFileSystemEntries(directory, name).Any();
}

/// <summary>
/// Classifies an executable rule's target conservatively: a rule is reported as not found only when the file
/// is on a ready fixed local drive and its nearest existing folder can be listed without that entry.
/// Network, removable, inaccessible or otherwise uncertain locations are reported as unverifiable.
/// </summary>
internal static class RuleTargetAnalyzer
{
    public static RuleTargetCheck Check(string path, IRuleTargetFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        if (string.IsNullOrWhiteSpace(path) || string.Equals(path, "System", StringComparison.OrdinalIgnoreCase))
            return RuleTargetCheck.NotChecked;
        if (path.IndexOfAny(['%', '*', '?', '{']) >= 0)
            return CannotVerify("The path contains variables or wildcards that the service resolves itself.");
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
            return CannotVerify("The file is on a network location whose availability can change.");
        if (!Path.IsPathFullyQualified(path))
            return CannotVerify("The path is not a full local path.");

        try
        {
            var root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root))
                return CannotVerify("The path has no drive.");
            switch (fileSystem.GetDriveType(root))
            {
                case DriveType.Fixed:
                    break;
                case DriveType.NoRootDirectory:
                    return CannotVerify($"Drive {root} is not present; it may be a disconnected removable or mapped drive.");
                case DriveType.Network:
                    return CannotVerify($"Drive {root} is a network drive whose availability can change.");
                case DriveType.Removable or DriveType.CDRom:
                    return CannotVerify($"Drive {root} is removable media that may not be inserted.");
                default:
                    return CannotVerify($"Drive {root} is not a fixed local drive.");
            }
            if (!fileSystem.IsReady(root))
                return CannotVerify($"Drive {root} is not ready.");
            if (fileSystem.FileExists(path))
                return new RuleTargetCheck(RuleTargetStatus.Present, string.Empty);
            if (fileSystem.DirectoryExists(path))
                return CannotVerify("The path refers to a folder, not an application file.");

            var child = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            var folder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path));
            while (folder is not null && !fileSystem.DirectoryExists(folder))
            {
                child = Path.GetFileName(folder);
                folder = Path.GetDirectoryName(folder);
            }
            if (folder is null || string.IsNullOrEmpty(child))
                return CannotVerify("No accessible parent folder could be checked.");
            if (fileSystem.HasEntry(folder, child))
                return CannotVerify("The file or one of its folders exists but cannot be accessed from this account.");
            return new RuleTargetCheck(RuleTargetStatus.NotFound,
                $"Target file not found: \"{child}\" is missing from {folder}. The application may have been uninstalled or moved.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException)
        {
            return CannotVerify($"The location could not be checked: {ex.Message}");
        }
    }

    public static string DescribeSummary(int notFound, int cannotVerify)
    {
        if (notFound == 0 && cannotVerify == 0)
            return string.Empty;
        var parts = new System.Collections.Generic.List<string>();
        if (notFound > 0)
            parts.Add($"{notFound} rule{(notFound == 1 ? " targets a file" : "s target files")} not found on this PC");
        if (cannotVerify > 0)
            parts.Add($"{cannotVerify} target{(cannotVerify == 1 ? string.Empty : "s")} could not be verified");
        return $"{string.Join("; ", parts)}. Review before removing; nothing is deleted automatically.";
    }

    private static RuleTargetCheck CannotVerify(string reason) => new(RuleTargetStatus.CannotVerify, reason);
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ModernTinyWall.TinyWall;

namespace ModernTinyWall.Exceptions;

public static class BlockedConnectionExplanation
{
    public static string Describe(FirewallLogEntry entry, IReadOnlyList<ExceptionRow> exceptions)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(exceptions);

        var matches = exceptions.Where(row =>
            string.Equals(row.SubjectType, "Global", StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrWhiteSpace(entry.AppPath) &&
             string.Equals(row.SubjectType, "Executable", StringComparison.OrdinalIgnoreCase) &&
             string.Equals(row.Details, entry.AppPath, StringComparison.OrdinalIgnoreCase))).ToArray();

        var text = new StringBuilder();
        text.AppendLine(entry.PendingConnectionId != 0
            ? "Observed: a connection is awaiting a decision; this is not a recorded block."
            : "Observed: the service reported a blocked connection.");
        text.AppendLine($"Time: {(entry.Timestamp == default ? "Unavailable" : entry.Timestamp.ToLocalTime().ToString("g"))}");
        text.AppendLine($"Direction: {entry.Direction}; protocol: {entry.Protocol}");
        text.AppendLine($"Application: {entry.AppPath ?? "Unavailable"}");
        text.AppendLine($"Remote address: {entry.RemoteIp ?? "Unavailable"}; port: {(entry.RemotePort > 0 ? entry.RemotePort.ToString() : "Unavailable")}");
        text.AppendLine("\nCurrent exceptions for this executable path or all applications:");
        if (matches.Length == 0)
            text.AppendLine("None found.");
        else
            foreach (var match in matches)
                text.AppendLine(!string.IsNullOrEmpty(match.ServiceName)
                    ? $"- Service {match.ServiceName}: {match.Policy} ({match.Duration}); the event does not establish its service identity."
                    : $"- {match.SubjectType}: {match.Policy} ({match.Duration})");

        if (matches.Any(row => row.Policy.Equals("Hard block", StringComparison.OrdinalIgnoreCase)) &&
            matches.Any(row => !row.Policy.Equals("Hard block", StringComparison.OrdinalIgnoreCase)))
            text.AppendLine("\nPossible conflict: both a hard block and another policy are present. Their applicability and precedence have not been established.");

        text.Append("These are current settings, not necessarily the settings at the time of the event. " +
            "Service, package, destination-specific and other Windows firewall rules may also apply. " +
            "The effective WFP rule and the reason for the block are not established. Review the rules before changing them.");
        return text.ToString();
    }
}

using System;
using ModernTinyWall.TinyWall;

namespace ModernTinyWall.Exceptions;

public static class FirewallPromptRulePreview
{
    public static string Describe(FirewallLogEntry entry, FirewallPromptDecision decision, AppExceptionTimer duration)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var application = entry.AppPath ?? "Unknown application";
        var destination = entry.RemoteIp ?? "Unknown address";
        var port = entry.RemotePort > 0 ? entry.RemotePort.ToString() : "any port";
        var expiry = duration switch
        {
            AppExceptionTimer.FOR_5_MINUTES => "5 minutes",
            AppExceptionTimer.FOR_30_MINUTES => "30 minutes",
            AppExceptionTimer.FOR_1_HOUR => "1 hour",
            AppExceptionTimer.FOR_4_HOURS => "4 hours",
            AppExceptionTimer.FOR_9_HOURS => "9 hours",
            AppExceptionTimer.FOR_24_HOURS => "19 hours",
            AppExceptionTimer.UNTIL_REBOOT => "until restart",
            _ => "unsupported duration"
        };
        var scope = decision switch
        {
            FirewallPromptDecision.AllowOnce => $"Allow outbound {entry.Protocol} to {destination}, {port}.\nDuration: {expiry}.",
            FirewallPromptDecision.AllowDestinationAlways => $"Allow outbound {entry.Protocol} to {destination}, {port}.\nDuration: permanent.",
            FirewallPromptDecision.AllowAlways => "Allow outbound traffic to any destination, port and protocol.\nDuration: permanent.",
            FirewallPromptDecision.DenyAlways => "Block inbound and outbound traffic to any destination, port and protocol.\nDuration: permanent.",
            _ => throw new ArgumentOutOfRangeException(nameof(decision))
        };
        var replacement = decision is FirewallPromptDecision.AllowAlways or FirewallPromptDecision.AllowDestinationAlways
            ? "\nExisting application-wide hard blocks for this executable will be removed; other rules may still apply."
            : string.Empty;
        return $"Application: {application}\n{scope}{replacement}\nThis rule can affect later connections as well.";
    }
}

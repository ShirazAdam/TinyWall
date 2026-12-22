using ModernTinyWall.TinyWall;
using System;
using System.Linq;

namespace ModernTinyWall.Models;

internal sealed record BlocklistInsights
{
    internal const string ObservedBlockLimits =
        "Blocklist match and deciding filter: unknown. The block record does not identify a hostname or the deciding filter. An IP address alone cannot identify the hostname.";

    internal const string CoverageLimits =
        "These settings do not verify the installed hosts file, loaded firewall filters or when either list was last updated.";

    internal static readonly BlocklistInsights Unavailable = new("Saved blocklist settings are unavailable from the TinyWall service.");

    private BlocklistInsights(string configuration, string? updateMetadata = null)
    {
        Configuration = configuration;
        UpdateMetadata = updateMetadata;
    }

    internal string Configuration { get; }
    internal string? UpdateMetadata { get; }
    internal string Coverage => UpdateMetadata is null ? Configuration : $"{Configuration}\n{UpdateMetadata}";

    internal static BlocklistInsights FromService(MessageType response, ServerConfiguration? config, ServerState? state)
    {
        if (response == MessageType.RESPONSE_LOCKED)
            return new("Saved blocklist settings are unavailable because the TinyWall service is locked.");

        if (response != MessageType.GET_SETTINGS || config?.Blocklists is not { } settings)
            return Unavailable;

        var metadata = state?.Update;
        return new(
            $"Saved machine-wide settings (TinyWall service): blocklists {(settings.EnableBlocklists ? "on" : "off")}; " +
            $"hosts list {ListSetting(settings.EnableHostsBlocklist, settings.EnableBlocklists)}; " +
            $"malware port list {ListSetting(settings.EnablePortBlocklist, settings.EnableBlocklists)}.",
            $"Sources: Windows hosts file for name resolution; TinyWall application database for malware port rules.\n" +
            $"Service update information (not proof of installation): {DescribeModule(metadata, "HostsFile", "hosts list")}; " +
            $"{DescribeModule(metadata, "Database", "application database")}.");
    }

    private static string ListSetting(bool enabled, bool masterEnabled) =>
        !enabled ? "off" : masterEnabled ? "on" : "on, but gated by the master setting";

    private static string DescribeModule(UpdateDescriptor? descriptor, string component, string label)
    {
        var count = descriptor?.Modules?.Count(module =>
            string.Equals(module?.Component, component, StringComparison.OrdinalIgnoreCase));
        return count switch
        {
            1 => $"{label} update entry reported",
            > 1 => $"{label} update information is ambiguous",
            _ => $"{label} update information is unavailable"
        };
    }
}

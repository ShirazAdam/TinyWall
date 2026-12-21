using ModernTinyWall.TinyWall;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ModernTinyWall.Models;

internal enum WindowsNetworkCategory
{
    Unknown,
    Public,
    Private,
    DomainAuthenticated
}

internal sealed record ObservedAdapter(string Id, string Name, string Description, string InterfaceType)
{
    public bool LooksLikeVpn => NetworkContextAnalyser.LooksLikeVpn(this);
}

internal sealed record ObservedNetwork(
    string Name,
    WindowsNetworkCategory Category,
    bool IsConnectedToInternet,
    IReadOnlyList<ObservedAdapter> Adapters)
{
    public bool LooksLikeVpn => Adapters.Any(adapter => adapter.LooksLikeVpn);
}

/// <param name="OtherActiveAdapters">Operational adapters that Windows did not attach to any connected network, such as some VPN tunnels.</param>
internal sealed record WindowsNetworkSnapshot(
    IReadOnlyList<ObservedNetwork> Networks,
    IReadOnlyList<ObservedAdapter> OtherActiveAdapters,
    string? Unavailable)
{
    public static WindowsNetworkSnapshot Failed(string reason) => new([], [], reason);
}

internal enum NetworkContextKind
{
    Unavailable,
    NoNetwork,
    Single,
    UnknownCategory,
    Multiple,
    Vpn
}

internal sealed record NetworkContext(NetworkContextKind Kind, WindowsNetworkCategory? Category, string Summary)
{
    /// <summary>True only for one connected, non-VPN network whose Windows category is known.</summary>
    public bool IsUnambiguous => Kind == NetworkContextKind.Single && Category is not null and not WindowsNetworkCategory.Unknown;
}

internal static class NetworkContextAnalyser
{
    private static readonly string[] VpnTokens =
    [
        "vpn", "tunnel", "wireguard", "wintun", "tap-windows", "openvpn", "anyconnect", "globalprotect", "pangp", "fortinet",
        "forticlient", "tailscale", "zerotier", "nordlynx", "mullvad", "juniper", "pulse secure", "sonicwall", "check point"
    ];

    public static string Describe(WindowsNetworkCategory category) => category switch
    {
        WindowsNetworkCategory.Public => "Public",
        WindowsNetworkCategory.Private => "Private",
        WindowsNetworkCategory.DomainAuthenticated => "Domain",
        _ => "Unknown"
    };

    public static bool LooksLikeVpn(ObservedAdapter adapter)
    {
        // 53 is IF_TYPE_PROP_VIRTUAL, which .NET has no name for and which many VPN drivers use.
        if (string.Equals(adapter.InterfaceType, "Ppp", StringComparison.OrdinalIgnoreCase)
            || string.Equals(adapter.InterfaceType, "Tunnel", StringComparison.OrdinalIgnoreCase)
            || adapter.InterfaceType == "53")
            return true;
        var text = $"{adapter.Name} {adapter.Description} ";
        return VpnTokens.Any(token => text.Contains(token, StringComparison.OrdinalIgnoreCase));
    }

    public static NetworkContext Assess(WindowsNetworkSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Unavailable is { } reason)
            return new(NetworkContextKind.Unavailable, null, $"Windows network information is unavailable ({reason}).");
        var vpn = snapshot.Networks.Any(network => network.LooksLikeVpn) || snapshot.OtherActiveAdapters.Any(adapter => adapter.LooksLikeVpn);
        if (vpn)
            return new(NetworkContextKind.Vpn, null,
                "A VPN or tunnel adapter appears to be active. Its traffic leaves through another network, so the Windows category does not reliably describe where you are connected.");
        if (snapshot.Networks.Count == 0)
            return new(NetworkContextKind.NoNetwork, null, "Windows reports no connected network.");
        if (snapshot.Networks.Count > 1)
            return new(NetworkContextKind.Multiple, null,
                $"Windows reports {snapshot.Networks.Count} connected networks ({string.Join(", ", snapshot.Networks.Select(network => $"{network.Name}: {Describe(network.Category)}"))}). Which one is in use depends on the destination, so this is treated as ambiguous.");
        var single = snapshot.Networks[0];
        if (single.Category == WindowsNetworkCategory.Unknown)
            return new(NetworkContextKind.UnknownCategory, WindowsNetworkCategory.Unknown,
                $"Connected to \"{single.Name}\", but Windows did not report a recognised network category.");
        return new(NetworkContextKind.Single, single.Category,
            $"Connected to one network, \"{single.Name}\", which Windows treats as {Describe(single.Category)}.");
    }
}

internal sealed record NetworkRow(string Title, string Details)
{
    public static IReadOnlyList<NetworkRow> Build(WindowsNetworkSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var rows = snapshot.Networks.Select(network => new NetworkRow(
            $"{network.Name} - {NetworkContextAnalyser.Describe(network.Category)}{(network.LooksLikeVpn ? " - possible VPN" : string.Empty)}",
            $"Internet access: {(network.IsConnectedToInternet ? "yes" : "not detected")}. Adapters: "
                + (network.Adapters.Count == 0 ? "none reported" : string.Join("; ", network.Adapters.Select(DescribeAdapter))) + "."))
            .ToList();
        rows.AddRange(snapshot.OtherActiveAdapters.Where(adapter => adapter.LooksLikeVpn).Select(adapter => new NetworkRow(
            $"{adapter.Name} - not attached to a Windows network - possible VPN",
            $"Adapter: {DescribeAdapter(adapter)}. Windows did not report a network category for it.")));
        return rows;
    }

    private static string DescribeAdapter(ObservedAdapter adapter) =>
        $"{adapter.Name} ({adapter.Description}, {adapter.InterfaceType}){(adapter.LooksLikeVpn ? ", possible VPN" : string.Empty)}";
}

internal sealed record TinyWallProfileSummary(
    string Name,
    bool IsActive,
    int PermanentRules,
    int TemporaryRules,
    int HardBlocks,
    IReadOnlyList<string> SpecialExceptions,
    bool AllowLocalSubnet,
    bool DisplayOffBlock)
{
    public string Label => IsActive ? $"{Name} (active)" : Name;

    public string Details =>
        $"{PermanentRules} permanent rule{(PermanentRules == 1 ? string.Empty : "s")}, {TemporaryRules} temporary, {HardBlocks} hard block{(HardBlocks == 1 ? string.Empty : "s")}; "
        + $"local subnet {(AllowLocalSubnet ? "allowed" : "blocked")}; display-off block {(DisplayOffBlock ? "on" : "off")}; "
        + (SpecialExceptions.Count == 0 ? "no special profiles" : $"special profiles: {string.Join(", ", SpecialExceptions)}");
}

internal sealed record TinyWallPolicySummary(
    string ActiveProfileName,
    FirewallMode Mode,
    bool LockHostsFile,
    bool BlocklistsEnabled,
    bool HostsBlocklist,
    bool PortBlocklist,
    IReadOnlyList<TinyWallProfileSummary> Profiles)
{
    public TinyWallProfileSummary Active => Profiles.First(profile => profile.IsActive);

    public static TinyWallPolicySummary Build(ServerConfiguration config, ServerState? state)
    {
        ArgumentNullException.ThrowIfNull(config);
        var active = config.ActiveProfileName;
        var profiles = config.Profiles.Select(profile => Summarise(profile, IsActiveName(profile.ProfileName, active))).ToList();
        // The service creates a missing active profile with no rules on first use, so show it that way rather than guessing.
        if (!profiles.Any(profile => profile.IsActive))
            profiles.Add(new TinyWallProfileSummary(active, true, 0, 0, 0, [], false, false));
        return new(active, state?.Mode ?? FirewallMode.Unknown, config.LockHostsFile, config.Blocklists.EnableBlocklists,
            config.Blocklists.EnableHostsBlocklist, config.Blocklists.EnablePortBlocklist,
            profiles.OrderByDescending(profile => profile.IsActive).ThenBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase).ToArray());
    }

    public static bool IsActiveName(string name, string activeName) =>
        string.Equals(name, activeName, StringComparison.InvariantCultureIgnoreCase);

    private static TinyWallProfileSummary Summarise(ServerProfileConfiguration profile, bool isActive) => new(
        profile.ProfileName,
        isActive,
        profile.AppExceptions.Count(rule => rule.Timer == AppExceptionTimer.Permanent),
        profile.AppExceptions.Count(rule => rule.Timer != AppExceptionTimer.Permanent),
        profile.AppExceptions.Count(rule => rule.Policy is HardBlockPolicy),
        profile.SpecialExceptions.Order(StringComparer.CurrentCultureIgnoreCase).ToArray(),
        profile.AllowLocalSubnet,
        profile.DisplayOffBlock);

    public IReadOnlyList<string> CoverageNotes()
    {
        var notes = new List<string>
        {
            $"TinyWall does not use the Windows network category. The active TinyWall profile, \"{ActiveProfileName}\", applies to every network adapter, including VPN and tunnel adapters.",
            $"Firewall mode: {DescribeMode(Mode)}. The mode applies on every network.",
            $"Active profile: {Active.Details}.",
            $"Machine-wide (every profile): hosts file lock {(LockHostsFile ? "on" : "off")}; blocklists {(BlocklistsEnabled ? $"on (hosts {(HostsBlocklist ? "on" : "off")}, malware ports {(PortBlocklist ? "on" : "off")})" : "off")}."
        };
        if (Active.AllowLocalSubnet)
            notes.Add("Allow local subnet is on for the active profile, so devices on whichever local network you join, including a public one, can reach this PC where other rules permit.");
        if (Profiles.Count > 1)
            notes.Add($"{Profiles.Count - 1} other stored profile{(Profiles.Count == 2 ? " is" : "s are")} saved but not applied.");
        return notes;
    }

    public static string DescribeMode(FirewallMode mode) => mode switch
    {
        FirewallMode.Normal => "Normal protection",
        FirewallMode.BlockAll => "Block all",
        FirewallMode.AllowOutgoing => "Allow outgoing",
        FirewallMode.Disabled => "Disabled",
        FirewallMode.Learning => "Auto-learn",
        _ => "Unknown"
    };
}

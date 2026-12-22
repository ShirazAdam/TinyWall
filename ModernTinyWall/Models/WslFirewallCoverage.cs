using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ModernTinyWall.Models;

internal enum HyperVQueryOutcome
{
    Ok,
    CmdletMissing,
    AccessDenied,
    Failed,
    TimedOut,
    PowerShellUnavailable,
    InvalidOutput
}

internal sealed record HyperVVmSetting(
    string Enabled,
    string DefaultInboundAction,
    string DefaultOutboundAction,
    string LoopbackEnabled,
    string AllowHostPolicyMerge);

internal sealed record HyperVProfileState(
    string Profile,
    string Enabled,
    string DefaultInboundAction,
    string DefaultOutboundAction,
    string AllowLocalFirewallRules);

internal sealed record HyperVRuleCounts(
    int Total,
    int Enabled,
    int WslSpecific,
    int InboundAllow,
    int InboundBlock,
    int OutboundAllow,
    int OutboundBlock);

/// <summary>The outcome of one read-only query of the Windows Firewall Hyper-V policy for the WSL VM creator.</summary>
internal sealed record HyperVFirewallQuery(
    HyperVQueryOutcome Outcome,
    string? Error,
    string FirewallService,
    bool WslCreatorRegistered,
    HyperVVmSetting? Setting,
    IReadOnlyList<HyperVProfileState> Profiles,
    HyperVRuleCounts? Rules)
{
    internal const string WslVmCreatorId = "{40E0AC32-46A5-438A-A0B2-2B479E8F2E90}";

    public static HyperVFirewallQuery Unavailable(HyperVQueryOutcome outcome, string? error) =>
        new(outcome, error, "Unknown", false, null, [], null);

    /// <summary>
    /// Parses the single JSON object written by the read-only query. Anything malformed becomes
    /// <see cref="HyperVQueryOutcome.InvalidOutput"/>; it is never interpreted as a disabled firewall.
    /// </summary>
    public static HyperVFirewallQuery Parse(string? output)
    {
        var json = output?.Split('\n').Select(line => line.Trim()).LastOrDefault(line => line.StartsWith('{'));
        if (json is null)
            return Unavailable(HyperVQueryOutcome.InvalidOutput, "The query produced no result.");
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Number(root, "Version") != 1)
                return Unavailable(HyperVQueryOutcome.InvalidOutput, "The query result was not recognised.");
            var outcome = Text(root, "Outcome") switch
            {
                "Ok" => HyperVQueryOutcome.Ok,
                "CmdletMissing" => HyperVQueryOutcome.CmdletMissing,
                "AccessDenied" => HyperVQueryOutcome.AccessDenied,
                "Failed" => HyperVQueryOutcome.Failed,
                _ => HyperVQueryOutcome.InvalidOutput
            };
            HyperVVmSetting? setting = null;
            if (root.TryGetProperty("Setting", out var settingElement) && settingElement.ValueKind == JsonValueKind.Object)
                setting = new(Text(settingElement, "Enabled"), Text(settingElement, "DefaultInboundAction"),
                    Text(settingElement, "DefaultOutboundAction"), Text(settingElement, "LoopbackEnabled"),
                    Text(settingElement, "AllowHostPolicyMerge"));
            var profiles = new List<HyperVProfileState>();
            if (root.TryGetProperty("Profiles", out var profilesElement))
            {
                var items = profilesElement.ValueKind switch
                {
                    JsonValueKind.Array => profilesElement.EnumerateArray().ToArray(),
                    JsonValueKind.Object => [profilesElement],
                    _ => []
                };
                profiles.AddRange(items.Where(item => item.ValueKind == JsonValueKind.Object).Take(8).Select(item => new HyperVProfileState(
                    Text(item, "Profile"), Text(item, "Enabled"), Text(item, "DefaultInboundAction"),
                    Text(item, "DefaultOutboundAction"), Text(item, "AllowLocalFirewallRules"))));
            }
            HyperVRuleCounts? rules = null;
            if (root.TryGetProperty("Rules", out var rulesElement) && rulesElement.ValueKind == JsonValueKind.Object)
                rules = new(Number(rulesElement, "Total"), Number(rulesElement, "Enabled"), Number(rulesElement, "WslSpecific"),
                    Number(rulesElement, "InboundAllow"), Number(rulesElement, "InboundBlock"),
                    Number(rulesElement, "OutboundAllow"), Number(rulesElement, "OutboundBlock"));
            var error = Text(root, "Error");
            return new(outcome, error.Length == 0 ? null : Shorten(error), Text(root, "FirewallService") is { Length: > 0 } service ? service : "Unknown",
                root.TryGetProperty("WslCreator", out var creator) && creator.ValueKind == JsonValueKind.True, setting, profiles, rules);
        }
        catch (JsonException)
        {
            return Unavailable(HyperVQueryOutcome.InvalidOutput, "The query result could not be read.");
        }
    }

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() ?? string.Empty : string.Empty;

    private static int Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number >= 0 ? number : 0;

    private static string Shorten(string value) => value.Length <= 300 ? value : value[..297] + "...";
}

/// <summary>What could be found out about WSL for the current user without starting it.</summary>
internal sealed record WslPresence(
    int RegisteredDistributions,
    bool StoreWslInstalled,
    WslConfigSettings Config)
{
    /// <summary>Unknown is -1: the per-user registration could not be read.</summary>
    public bool AppearsAbsent => RegisteredDistributions == 0 && !StoreWslInstalled;
}

internal sealed record WslConfigSettings(bool Exists, string? NetworkingMode, string? Firewall, string? Problem)
{
    internal const int MaximumLength = 64 * 1024;

    public static WslConfigSettings Missing { get; } = new(false, null, null, null);

    /// <summary>Reads the [wsl2] networkingMode and firewall keys from .wslconfig text. Nothing else is retained.</summary>
    public static WslConfigSettings Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string? section = null;
        string? networkingMode = null;
        string? firewall = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';')
                continue;
            if (line[0] == '[')
            {
                section = line.TrimStart('[').Split(']')[0].Trim();
                continue;
            }
            if (!string.Equals(section, "wsl2", StringComparison.OrdinalIgnoreCase))
                continue;
            var separator = line.IndexOf('=');
            if (separator <= 0)
                continue;
            var key = line[..separator].Trim();
            var value = line[(separator + 1)..].Split('#')[0].Trim().Trim('"');
            if (value.Length is 0 or > 40)
                continue;
            if (key.Equals("networkingMode", StringComparison.OrdinalIgnoreCase))
                networkingMode = value;
            else if (key.Equals("firewall", StringComparison.OrdinalIgnoreCase))
                firewall = value;
        }
        return new(true, networkingMode, firewall, null);
    }
}

internal sealed record WslCoverageSnapshot(
    DateTimeOffset ReadAt,
    int WindowsBuild,
    int UpdateBuildRevision,
    WslPresence Wsl,
    HyperVFirewallQuery Query);

internal enum WslCoverageStatus
{
    Enabled,
    Disabled,
    NotConfigured,
    NoWslSetting,
    ServiceNotRunning,
    AccessDenied,
    Unsupported,
    QueryFailed
}

internal sealed record WslCoverageAssessment(WslCoverageStatus Status, bool IsCertain, string Title, string Summary, IReadOnlyList<string> Notes);

/// <summary>
/// Turns a read-only snapshot into wording. Only an explicit, successful report of Enabled = False is described as
/// disabled; unsupported systems, missing cmdlets, access problems, a stopped service and unreadable results stay uncertain.
/// </summary>
internal static class WslCoverageAssessor
{
    internal const int MinimumSupportedBuild = 22621;

    public static WslCoverageAssessment Assess(WslCoverageSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var query = snapshot.Query;
        var notes = new List<string>();
        var (status, certain, title, summary) = query.Outcome switch
        {
            HyperVQueryOutcome.PowerShellUnavailable => (WslCoverageStatus.Unsupported, false, "Could not be checked",
                "Windows PowerShell, which provides the read-only Hyper-V firewall query, was not found. The Hyper-V firewall state is unknown."),
            HyperVQueryOutcome.CmdletMissing => (WslCoverageStatus.Unsupported, false, "Not available on this Windows",
                snapshot.WindowsBuild is > 0 and < MinimumSupportedBuild
                    ? $"Hyper-V firewall needs Windows 11 version 22H2 (build {MinimumSupportedBuild}) or later; this PC reports build {snapshot.WindowsBuild}. Its state is not known, so it is not reported as on or off."
                    : "This Windows edition or build does not provide the Hyper-V firewall commands. Its state is not known, so it is not reported as on or off."),
            HyperVQueryOutcome.AccessDenied => (WslCoverageStatus.AccessDenied, false, "Access denied",
                "Windows refused to let this account read the Hyper-V firewall policy. Its state is unknown; Modern TinyWall does not ask for elevation for this check."),
            HyperVQueryOutcome.TimedOut => (WslCoverageStatus.QueryFailed, false, "Could not be checked",
                "The read-only query did not finish in time. The Hyper-V firewall state is unknown."),
            HyperVQueryOutcome.Failed or HyperVQueryOutcome.InvalidOutput => (WslCoverageStatus.QueryFailed, false, "Could not be checked",
                "The read-only query failed or returned something unrecognised. The Hyper-V firewall state is unknown."),
            _ => Reported(query)
        };
        if (query.Error is { } error && query.Outcome != HyperVQueryOutcome.Ok)
            notes.Add($"Windows reported: {error}");

        if (query.Outcome == HyperVQueryOutcome.Ok && !string.Equals(query.FirewallService, "Running", StringComparison.OrdinalIgnoreCase))
        {
            status = WslCoverageStatus.ServiceNotRunning;
            certain = false;
            title += " (service not running)";
            summary += $" The Windows Defender Firewall service is reported as {Describe(query.FirewallService)}, so these settings may not be enforced.";
        }

        var wsl = snapshot.Wsl;
        if (wsl.AppearsAbsent)
            notes.Add("WSL does not appear to be set up for this user (no registered distributions and no Microsoft Store WSL). The policy above applies only if WSL is used.");
        else if (wsl.RegisteredDistributions < 0)
            notes.Add("Whether WSL distributions are registered for this user could not be read.");
        if (wsl.Config.Problem is { } problem)
            notes.Add($"The .wslconfig file could not be read: {problem}");
        if (wsl.Config.Firewall is { } firewall)
            notes.Add(IsFalse(firewall)
                ? "Your .wslconfig sets firewall=false under [wsl2]. WSL then asks Windows not to apply Hyper-V firewall filtering to the WSL VMs it starts for you, whatever the setting above says."
                : $"Your .wslconfig sets firewall={firewall} under [wsl2].");
        if (wsl.Config.NetworkingMode is { } mode)
            notes.Add($"Your .wslconfig sets networkingMode={mode} under [wsl2]. Without it, WSL uses its default networking mode.");
        notes.Add("How these settings filter WSL traffic also depends on the installed WSL version and its networking mode. Modern TinyWall reports the configuration Windows returns; it does not test traffic.");
        return new(status, certain, title, summary, notes);
    }

    /// <summary>Windows Firewall's application rules, and TinyWall's, identify Windows executables, not Linux processes.</summary>
    public static IReadOnlyList<string> TinyWallRelationship() =>
    [
        "Hyper-V firewall is a separate Windows Firewall policy for WSL and other Hyper-V based containers, with its own settings, per-network-type profiles and rules. Modern TinyWall does not manage it and has not changed it.",
        "TinyWall's application exceptions, like ordinary Windows Firewall application rules, match Windows executables. Linux processes inside WSL are not Windows executables, so their traffic may not match, or be shown as, a TinyWall application exception.",
        "Use the Windows links below or Microsoft's documentation to review or change Hyper-V firewall settings. Changing them usually needs administrator rights."
    ];

    public static IReadOnlyList<string> Details(WslCoverageSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var query = snapshot.Query;
        var lines = new List<string>
        {
            $"Source: Windows Firewall Hyper-V policy (active store) for the WSL VM creator {HyperVFirewallQuery.WslVmCreatorId}, read with the Windows PowerShell NetSecurity Get commands. Read-only; nothing was changed.",
            $"Read at: {snapshot.ReadAt.LocalDateTime.ToString("G", CultureInfo.CurrentCulture)}.",
            snapshot.WindowsBuild > 0 ? $"Windows build: {snapshot.WindowsBuild}{(snapshot.UpdateBuildRevision > 0 ? $".{snapshot.UpdateBuildRevision}" : string.Empty)}." : "Windows build: unknown.",
            $"Windows Defender Firewall service: {Describe(query.FirewallService)}."
        };
        if (query.Outcome != HyperVQueryOutcome.Ok)
            return lines;
        lines.Add(query.WslCreatorRegistered ? "WSL is registered with Windows as a Hyper-V firewall VM creator." : "Windows did not list WSL as a Hyper-V firewall VM creator.");
        if (query.Setting is { } setting)
        {
            lines.Add($"WSL setting: Enabled {Describe(setting.Enabled)}; default inbound {Describe(setting.DefaultInboundAction)}; default outbound {Describe(setting.DefaultOutboundAction)}.");
            lines.Add($"Host-to-WSL loopback traffic allowed without rules: {Describe(setting.LoopbackEnabled)}. Merge of host Windows Firewall policy: {Describe(setting.AllowHostPolicyMerge)}.");
        }
        foreach (var profile in query.Profiles)
            lines.Add($"{Describe(profile.Profile)} profile: Enabled {Describe(profile.Enabled)}; default inbound {Describe(profile.DefaultInboundAction)}; default outbound {Describe(profile.DefaultOutboundAction)}; local Hyper-V firewall rules allowed {Describe(profile.AllowLocalFirewallRules)}.");
        if (query.Rules is { } rules)
            lines.Add($"Hyper-V firewall rules that can apply to WSL: {rules.Total:N0} ({rules.WslSpecific:N0} specific to WSL, the rest for any VM creator); {rules.Enabled:N0} enabled, of which inbound allow {rules.InboundAllow:N0}, inbound block {rules.InboundBlock:N0}, outbound allow {rules.OutboundAllow:N0}, outbound block {rules.OutboundBlock:N0}.");
        return lines;
    }

    private static (WslCoverageStatus, bool, string, string) Reported(HyperVFirewallQuery query)
    {
        if (query.Setting is not { } setting)
            return (WslCoverageStatus.NoWslSetting, false, "No WSL setting reported",
                query.WslCreatorRegistered
                    ? "Windows returned no Hyper-V firewall setting for WSL. This is not reported as off: Windows defaults may apply."
                    : "Windows returned no Hyper-V firewall setting for WSL and did not list WSL as a VM creator. This is not reported as off.");
        if (IsTrue(setting.Enabled))
            return (WslCoverageStatus.Enabled, true, "On for WSL",
                $"Windows reports Hyper-V firewall as enabled for WSL, with default inbound {Describe(setting.DefaultInboundAction)} and default outbound {Describe(setting.DefaultOutboundAction)}.");
        if (IsFalse(setting.Enabled))
            return (WslCoverageStatus.Disabled, true, "Off for WSL",
                "Windows reports Hyper-V firewall as disabled for WSL, so its settings and rules do not filter WSL traffic.");
        return (WslCoverageStatus.NotConfigured, false, "Not configured",
            $"Windows reports the WSL Hyper-V firewall setting as {Describe(setting.Enabled)}; the effective state depends on Windows defaults and is not reported as on or off.");
    }

    private static bool IsTrue(string value) => value.Equals("True", StringComparison.OrdinalIgnoreCase) || value == "1";

    private static bool IsFalse(string value) => value.Equals("False", StringComparison.OrdinalIgnoreCase) || value == "0";

    private static string Describe(string value) => value.Trim() switch
    {
        "" => "not reported",
        "True" or "1" => "Yes",
        "False" or "0" => "No",
        "NotConfigured" => "not configured",
        var text => text
    };
}

internal static class WslConfigReader
{
    public static WslConfigSettings Read(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
                return WslConfigSettings.Missing;
            if (info.Length > WslConfigSettings.MaximumLength)
                return new(true, null, null, "it is larger than expected, so it was not read.");
            return WslConfigSettings.Parse(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            return new(true, null, null, ex.Message);
        }
    }
}

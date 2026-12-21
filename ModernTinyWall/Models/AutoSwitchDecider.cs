using System;
using System.Collections.Generic;

namespace ModernTinyWall.Models;

internal enum AutoSwitchAction
{
    None,
    Stay,
    Consider
}

internal sealed record AutoSwitchDecision(AutoSwitchAction Action, string? Target, string Message);

/// <summary>
/// Decides whether opt-in automatic switching should even consider a profile. Anything other than one connected, non-VPN
/// network with a known Windows category keeps the current profile. Whether a candidate is applied is decided afterwards
/// from its preview: only switches that do not widen access are applied without the user.
/// </summary>
internal static class AutoSwitchDecider
{
    public static readonly WindowsNetworkCategory[] MappableCategories =
        [WindowsNetworkCategory.Public, WindowsNetworkCategory.Private, WindowsNetworkCategory.DomainAuthenticated];

    public static AutoSwitchDecision Decide(bool enabled, IReadOnlyDictionary<string, string>? mappings, NetworkContext context, string activeProfile)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!enabled)
            return new(AutoSwitchAction.None, null, string.Empty);
        if (!context.IsUnambiguous)
            return new(AutoSwitchAction.Stay, null, $"Staying on \"{activeProfile}\". {context.Summary}");
        if (mappings is null || !mappings.TryGetValue(context.Category!.Value.ToString(), out var target) || string.IsNullOrWhiteSpace(target))
            return new(AutoSwitchAction.None, null, string.Empty);
        if (TinyWallPolicySummary.IsActiveName(target, activeProfile))
            return new(AutoSwitchAction.None, target, string.Empty);
        return new(AutoSwitchAction.Consider, target,
            $"This {NetworkContextAnalyser.Describe(context.Category.Value)} network is set to use \"{target}\".");
    }
}

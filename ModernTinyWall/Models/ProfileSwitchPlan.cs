using ModernTinyWall.Exceptions;
using ModernTinyWall.TinyWall;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ModernTinyWall.Models;

internal enum ProfileChangeEffect
{
    Widens,
    Narrows,
    Neutral
}

internal sealed record ProfileChangeItem(ProfileChangeEffect Effect, string Description);

/// <summary>What switching the active TinyWall profile would change. A plan with a refusal must not be applied.</summary>
internal sealed record ProfileSwitchPlan(
    string FromProfile,
    string ToProfile,
    IReadOnlyList<ProfileChangeItem> Items,
    IReadOnlyList<string> DroppedTemporaryRules,
    string? Refusal)
{
    public bool IsAllowed => Refusal is null;
    public bool Widens => Items.Any(item => item.Effect == ProfileChangeEffect.Widens);

    public string Describe()
    {
        if (Refusal is not null)
            return Refusal;
        var text = new StringBuilder($"Switch the active TinyWall profile from \"{FromProfile}\" to \"{ToProfile}\".\n");
        text.Append(Widens
            ? "\nThis may WIDEN access or cannot be proven safe; review and confirm it.\n"
            : "\nThe preview has not identified an access-widening change.\n");
        Append(text, "Allows more or requires review", ProfileChangeEffect.Widens);
        Append(text, "Allows less", ProfileChangeEffect.Narrows);
        Append(text, "Other changes", ProfileChangeEffect.Neutral);
        if (DroppedTemporaryRules.Count > 0)
        {
            text.Append($"\nNot carried over (expired or from before the last restart), removed from \"{ToProfile}\":\n");
            foreach (var rule in DroppedTemporaryRules)
                text.Append("  - ").Append(rule).Append('\n');
        }

        text.Append("\nFirewall mode, the hosts file lock and blocklists apply to every profile and are not changed. Rules stay saved in \"")
            .Append(FromProfile).Append("\" and can be switched back to later.");
        return text.ToString();
    }

    private void Append(StringBuilder text, string heading, ProfileChangeEffect effect)
    {
        var items = Items.Where(item => item.Effect == effect).ToArray();
        if (items.Length == 0)
            return;
        text.Append('\n').Append(heading).Append(":\n");
        foreach (var item in items)
            text.Append("  - ").Append(item.Description).Append('\n');
    }
}

internal static class ProfileSwitchPlanner
{
    public const int MaxNameLength = 64;

    public static ServerProfileConfiguration? Find(ServerConfiguration config, string name, out int matches)
    {
        var found = config.Profiles.Where(profile => TinyWallPolicySummary.IsActiveName(profile.ProfileName, name)).ToArray();
        matches = found.Length;
        return found.FirstOrDefault();
    }

    public static ServerProfileConfiguration ActiveOrEmpty(ServerConfiguration config) =>
        Find(config, config.ActiveProfileName, out _) ?? new ServerProfileConfiguration(config.ActiveProfileName);

    public static ProfileSwitchPlan Plan(ServerConfiguration config, ServerState? state, string target, DateTime now, DateTime lastBoot)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        var from = config.ActiveProfileName;
        string? Refuse()
        {
            if (TinyWallPolicySummary.IsActiveName(target, from))
                return $"\"{from}\" is already the active profile; nothing would change.";
            if (Find(config, from, out var activeMatches) is not null && activeMatches > 1)
                return $"More than one stored profile is named \"{from}\", so the active one cannot be identified safely. Nothing will be switched.";
            if (Find(config, target, out var matches) is null)
                return $"No stored profile is named \"{target}\". Refresh and choose again.";
            if (matches > 1)
                return $"More than one stored profile is named \"{target}\", so the one the service would use cannot be identified safely. Nothing will be switched.";
            if (state?.Mode == FirewallMode.Learning)
                return "TinyWall is in auto-learn mode, which saves learned rules into whichever profile is active when it ends. Leave auto-learn mode before switching profiles.";
            return null;
        }

        var refusal = Refuse();
        if (refusal is not null)
            return new ProfileSwitchPlan(from, target, [], [], refusal);
        var targetProfile = Find(config, target, out _)!;
        var current = ActiveOrEmpty(config);
        var dropped = targetProfile.AppExceptions.Where(rule => IsStaleTemporary(rule, now, lastBoot)).ToArray();
        var kept = targetProfile.AppExceptions.Except(dropped).ToArray();
        return new ProfileSwitchPlan(from, targetProfile.ProfileName, Compare(current, current.AppExceptions, targetProfile, kept),
            dropped.Select(DescribeRule).ToArray(), null);
    }

    /// <summary>Switches <paramref name="config"/> to <paramref name="target"/>, dropping its stale temporary rules first.</summary>
    public static void Apply(ServerConfiguration config, string target, DateTime now, DateTime lastBoot)
    {
        var profile = Find(config, target, out var matches);
        if (profile is null || matches != 1)
            throw new InvalidOperationException("The target profile cannot be identified.");
        profile.AppExceptions.RemoveAll(rule => IsStaleTemporary(rule, now, lastBoot));
        config.ActiveProfileName = profile.ProfileName;
    }

    /// <summary>
    /// True for temporary rules the service would not honour if it pruned now. The service prunes only the active profile,
    /// so rules in a stored profile can outlive their timer or a restart.
    /// </summary>
    public static bool IsStaleTemporary(FirewallExceptionV3 rule, DateTime now, DateTime lastBoot)
    {
        if (rule.Timer == AppExceptionTimer.Permanent)
            return false;
        if (rule.Timer == AppExceptionTimer.UNTIL_REBOOT)
            return rule.CreationDate <= lastBoot;
        if ((int)rule.Timer <= 0 || rule.Timer == AppExceptionTimer.Invalid)
            return true;
        try
        {
            return rule.CreationDate.AddMinutes((int)rule.Timer) <= now;
        }
        catch (ArgumentOutOfRangeException)
        {
            return true;
        }
    }

    internal static IReadOnlyList<ProfileChangeItem> Compare(
        ServerProfileConfiguration from, IReadOnlyCollection<FirewallExceptionV3> fromRules,
        ServerProfileConfiguration to, IReadOnlyCollection<FirewallExceptionV3> toRules)
    {
        var items = new List<ProfileChangeItem>();
        if (!from.AllowLocalSubnet && to.AllowLocalSubnet)
            items.Add(new(ProfileChangeEffect.Widens, "Allow local subnet is switched on"));
        else if (from.AllowLocalSubnet && !to.AllowLocalSubnet)
            items.Add(new(ProfileChangeEffect.Narrows, "Allow local subnet is switched off"));
        if (from.DisplayOffBlock && !to.DisplayOffBlock)
            items.Add(new(ProfileChangeEffect.Widens, "Blocking while the display is off is switched off"));
        else if (to.DisplayOffBlock)
            items.Add(new(ProfileChangeEffect.Widens, "Display-off blocking can replace allow rules' remote addresses with the local subnet, which may allow additional traffic while the display is off; live inherited rules may also differ"));

        var fromTemporary = fromRules.Where(rule => rule.Timer != AppExceptionTimer.Permanent).Select(ExactRule).ToArray();
        var toTemporary = toRules.Where(rule => rule.Timer != AppExceptionTimer.Permanent).Select(ExactRule).ToArray();
        if (!fromTemporary.SequenceEqual(toTemporary, StringComparer.Ordinal))
            items.Add(new(ProfileChangeEffect.Widens, "Temporary rules or their expiry differ; their future effect cannot be proven safe"));

        var rulesChanged = !fromRules.Select(ExactRule).SequenceEqual(toRules.Select(ExactRule), StringComparer.Ordinal);
        var specialChanged = !from.SpecialExceptions.SequenceEqual(to.SpecialExceptions, StringComparer.Ordinal);
        if ((rulesChanged || specialChanged)
            && (fromRules.Any(rule => rule.ChildProcessesInherit) || toRules.Any(rule => rule.ChildProcessesInherit)
                || from.SpecialExceptions.Count != 0 || to.SpecialExceptions.Count != 0))
            items.Add(new(ProfileChangeEffect.Widens, "Rule inheritance or special-profile contents may change the effective rules for child processes"));

        foreach (var name in to.SpecialExceptions.Except(from.SpecialExceptions, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
            items.Add(new(ProfileChangeEffect.Widens, $"Special profile enabled: {name.Replace('_', ' ')}"));
        foreach (var name in from.SpecialExceptions.Except(to.SpecialExceptions, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
            items.Add(new(ProfileChangeEffect.Narrows, $"Special profile disabled: {name.Replace('_', ' ')}"));

        var fromKeys = fromRules.Select(rule => (Key: Fingerprint(rule), Permanent: rule.Timer == AppExceptionTimer.Permanent)).ToArray();
        var toKeys = toRules.Select(rule => (Key: Fingerprint(rule), Permanent: rule.Timer == AppExceptionTimer.Permanent)).ToArray();
        foreach (var rule in toRules)
        {
            var key = Fingerprint(rule);
            var permanent = rule.Timer == AppExceptionTimer.Permanent;
            if (fromKeys.Any(item => item.Key == key && (item.Permanent || !permanent)))
                continue;
            var existsTemporarily = fromKeys.Any(item => item.Key == key);
            if (IsBlockOnly(rule.Policy))
                items.Add(new(ProfileChangeEffect.Narrows, $"Adds {DescribeRule(rule)}"));
            else
                items.Add(new(ProfileChangeEffect.Widens, existsTemporarily
                    ? $"Keeps permanently what is only temporary now: {DescribeRule(rule)}"
                    : $"Adds {DescribeRule(rule)}"));
        }

        foreach (var rule in fromRules)
        {
            var key = Fingerprint(rule);
            if (toKeys.Any(item => item.Key == key))
                continue;
            items.Add(ContainsBlock(rule.Policy)
                ? new(ProfileChangeEffect.Widens, $"Removes {DescribeRule(rule)}")
                : new(ProfileChangeEffect.Narrows, $"Removes {DescribeRule(rule)}"));
        }

        items.Add(new(ProfileChangeEffect.Neutral, $"Application rules: {fromRules.Count} now, {toRules.Count} after switching"));
        return items;
    }

    public static string DescribeRule(FirewallExceptionV3 rule)
    {
        var row = ExceptionDescriptor.CreateRow(rule);
        var timer = rule.Timer switch
        {
            AppExceptionTimer.Permanent => "permanent",
            AppExceptionTimer.UNTIL_REBOOT => "until restart",
            _ => "temporary"
        };
        return $"{row.Policy} for {row.Name} ({row.SubjectType}, {timer})";
    }

    private static bool IsBlockOnly(ExceptionPolicy? policy) => policy switch
    {
        HardBlockPolicy => true,
        RuleListPolicy list => list.Rules.Count > 0 && list.Rules.All(rule => rule.Action == RuleAction.Block),
        _ => false
    };

    private static bool ContainsBlock(ExceptionPolicy? policy) => policy switch
    {
        HardBlockPolicy => true,
        RuleListPolicy list => list.Rules.Any(rule => rule.Action == RuleAction.Block),
        null => true,
        _ => false
    };

    private static string Fingerprint(FirewallExceptionV3 rule)
    {
        var copy = SerialisationHelper.Deserialise(SerialisationHelper.Serialise(rule), FirewallExceptionV3.Default);
        copy.Id = Guid.Empty;
        copy.CreationDate = default;
        copy.Timer = AppExceptionTimer.Permanent;
        return Encoding.UTF8.GetString(SerialisationHelper.Serialise(copy));
    }

    private static string ExactRule(FirewallExceptionV3 rule) => Encoding.UTF8.GetString(SerialisationHelper.Serialise(rule));

    public static string? ValidateNewName(ServerConfiguration config, string? name)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
            return "Enter a profile name.";
        if (trimmed.Length > MaxNameLength)
            return $"Profile names can be at most {MaxNameLength} characters.";
        if (trimmed.Any(char.IsControl))
            return "Profile names cannot contain control characters.";
        if (Find(config, trimmed, out _) is not null || TinyWallPolicySummary.IsActiveName(trimmed, config.ActiveProfileName))
            return $"A profile named \"{trimmed}\" already exists.";
        return null;
    }

    /// <summary>
    /// Creates a stored, inactive profile. A copy takes only the active profile's permanent rules and settings, with new
    /// rule identifiers; an empty profile has no rules, no special profiles and local subnet blocked.
    /// </summary>
    public static ServerProfileConfiguration CreateProfile(ServerConfiguration config, string name, bool copyActive)
    {
        var profile = new ServerProfileConfiguration(name.Trim());
        if (!copyActive)
            return profile;
        var active = ActiveOrEmpty(config);
        profile.AllowLocalSubnet = active.AllowLocalSubnet;
        profile.DisplayOffBlock = active.DisplayOffBlock;
        profile.SpecialExceptions.AddRange(active.SpecialExceptions);
        foreach (var rule in active.AppExceptions.Where(rule => rule.Timer == AppExceptionTimer.Permanent))
        {
            var copy = SerialisationHelper.Deserialise(SerialisationHelper.Serialise(rule), FirewallExceptionV3.Default);
            copy.RegenerateId();
            profile.AppExceptions.Add(copy);
        }

        return profile;
    }
}

using ModernTinyWall.Models;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ModernTinyWall.Services;

internal interface IOptionsService
{
    Task<ModernTinyWallOptions> LoadAsync();
    Task SaveAsync(ModernTinyWallOptions options);
    Task UpdateAsync(Func<ModernTinyWallOptions, ModernTinyWallOptions> update);
}

internal sealed record ModernTinyWallOptions
{
    public bool MinimiseToTray { get; init; } = true;
    public bool CloseToTray { get; init; } = true;
    public NetworkActivitySeries VisibleNetworkSeries { get; init; } = NetworkActivitySeries.All;
    public bool ShowProtectionCard { get; init; } = true;
    public bool ShowConnectionsCard { get; init; } = true;
    public bool ShowBlockedTrafficCard { get; init; } = true;
    public bool CollectConnectionHistory { get; init; }
    public bool CollectConnectionHistoryInTray { get; init; }
    public string[] ConnectionHistoryExcludedPaths { get; init; } = [];
    public int ConnectionHistoryRetentionDays { get; init; } = 30;
    public bool NotifyFirstObservedActivity { get; init; }
    public DateTimeOffset? FirstObservedNotificationsSnoozedUntil { get; init; }
    public bool NotifyApplicationChanges { get; init; }
    public DataUsageBudget[]? DataUsageBudgets { get; init; } = [];
    public DataUsageBudgetAlert[]? DataUsageBudgetAlerts { get; init; } = [];
    public bool DataUsageBudgetNotificationsEnabled { get; init; } = true;
    public bool NetworkProfileAutoSwitch { get; init; }
    public Dictionary<string, string>? NetworkProfileMappings { get; init; } = new();
    public ProfileSchedule? ProfileSchedule { get; init; } = new();
    public bool OnboardingComplete { get; init; }
    public Dictionary<Guid, string> RuleTags { get; init; } = new();
    public Dictionary<string, TablePreferences> Tables { get; init; } = new();
    public int? WindowWidth { get; init; }
    public int? WindowHeight { get; init; }
    public bool WindowMaximised { get; init; }
}

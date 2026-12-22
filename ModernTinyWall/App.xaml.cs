using Microsoft.UI.Xaml;
using Microsoft.Extensions.DependencyInjection;
using ModernTinyWall.Exceptions;
using ModernTinyWall.Services;
using ModernTinyWall.Models;
using ModernTinyWall.ViewModels;
using ModernTinyWall.Windows;
using System;
using System.IO;
using Microsoft.UI.Dispatching;

namespace ModernTinyWall;

public partial class App : Application
{
    private Window? _window;

    internal static Window? MainWindow { get; private set; }
    internal static UiPreviewOptions PreviewOptions { get; private set; } = new();

    internal static IServiceProvider Services { get; private set; } = null!;

    public App()
    {
        Services = ConfigureServices();
        InitializeComponent();
    }

    private static IServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ITinyWallExceptionStore>(_ => new TinyWallExceptionStore(
            new RuleChangeReviewer(DispatcherQueue.GetForCurrentThread()),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModernTinyWall", "rule-change-history.json")));
        services.AddSingleton<IConnectionsService, ConnectionsService>();
        services.AddSingleton<ConnectionHistoryService>();
        services.AddSingleton<FirstObservedNotificationQueue>();
        services.AddSingleton(sp => new ApplicationChangeMonitor(sp.GetRequiredService<ITinyWallExceptionStore>()));
        services.AddSingleton<DataUsageBudgetMonitor>();
        services.AddSingleton(sp => new ConnectivityRepairService(
            sp.GetRequiredService<ConnectionHistoryService>(),
            sp.GetRequiredService<ITinyWallExceptionStore>(),
            new OptionsService()));
        services.AddSingleton<NetworkProfilesService>();
        services.AddSingleton(sp => new NetworkProfileMonitor(sp.GetRequiredService<NetworkProfilesService>(), new OptionsService()));
        services.AddSingleton<FirewallPromptMonitor>();
        services.AddSingleton<FirewallPromptInbox>();
        services.AddSingleton(_ => new SettingsPageViewModel(new SettingsService(), new MaintenanceService(),
            SettingsService.CreateFallbackSections()));
        return services.BuildServiceProvider();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        PreviewOptions = UiPreviewOptions.Parse(Environment.GetCommandLineArgs()[1..]);
        _ = Services.GetRequiredService<SettingsPageViewModel>().EnsureLoadedAsync();
        var window = new MainWindow();
        _window = window;
        MainWindow = window;
        if (ModernClientStartup.IsStartup(Environment.GetCommandLineArgs()[1..]))
            window.StartInTray();
        else
            window.Activate();
        _ = window.ConfigureConnectionHistoryAsync();
    }
}

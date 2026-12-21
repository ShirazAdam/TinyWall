using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ModernTinyWall.Models;
using ModernTinyWall.Services;
using System;
using System.Diagnostics;

namespace ModernTinyWall.Views;

public sealed partial class NetworkProfilesPage : Page
{
    private readonly NetworkProfilesService _service = new();
    private bool _loading;

    public NetworkProfilesPage()
    {
        InitializeComponent();
        Loaded += async (_, _) => await LoadAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private async System.Threading.Tasks.Task LoadAsync()
    {
        if (_loading)
            return;
        _loading = true;
        BusyRing.IsActive = true;
        try
        {
            Render(await _service.GetOverviewAsync());
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Network profiles could not be read: {ex}");
            ContextBar.Severity = InfoBarSeverity.Error;
            ContextBar.Message = $"Network information could not be read ({ex.Message}).";
        }
        finally
        {
            BusyRing.IsActive = false;
            _loading = false;
        }
    }

    private void Render(NetworkProfilesOverview overview)
    {
        ContextBar.Message = overview.Context.Summary;
        ContextBar.Severity = overview.Context.Kind switch
        {
            NetworkContextKind.Single => InfoBarSeverity.Informational,
            NetworkContextKind.Unavailable => InfoBarSeverity.Error,
            _ => InfoBarSeverity.Warning
        };
        NetworksList.ItemsSource = NetworkRow.Build(overview.Windows);
        PolicyBar.IsOpen = overview.Policy is null;
        PolicyBar.Message = overview.PolicyUnavailable ?? string.Empty;
        CoverageList.ItemsSource = overview.Policy?.CoverageNotes() ?? [];
        ProfilesList.ItemsSource = overview.Policy?.Profiles ?? [];
        UpdatedText.Text = $"Updated {DateTime.Now:T}";
    }
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ModernTinyWall.Models;
using ModernTinyWall.Services;
using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace ModernTinyWall.Views;

public sealed partial class WslCoveragePage : Page
{
    private const string WindowsSecurityFirewallUri = "windowsdefender://network/";
    private const string HyperVFirewallHelpUri = "https://learn.microsoft.com/windows/security/operating-system-security/network-security/windows-firewall/hyper-v-firewall";
    private const string WslNetworkingHelpUri = "https://learn.microsoft.com/windows/wsl/networking";
    private bool _loading;

    public WslCoveragePage()
    {
        InitializeComponent();
        RelationshipList.ItemsSource = WslCoverageAssessor.TinyWallRelationship();
        Loaded += async (_, _) => await LoadAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private async Task LoadAsync()
    {
        if (_loading)
            return;
        _loading = true;
        BusyRing.IsActive = true;
        RefreshButton.IsEnabled = false;
        try
        {
            Render(await WslCoverageReader.ReadAsync());
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"WSL coverage could not be read: {ex}");
            StatusBar.Severity = InfoBarSeverity.Error;
            StatusBar.Title = "Could not be checked";
            StatusBar.Message = $"The Hyper-V firewall state is unknown ({ex.Message}).";
        }
        finally
        {
            BusyRing.IsActive = false;
            RefreshButton.IsEnabled = true;
            _loading = false;
        }
    }

    private void Render(WslCoverageSnapshot snapshot)
    {
        var assessment = WslCoverageAssessor.Assess(snapshot);
        StatusBar.Title = assessment.Title;
        StatusBar.Message = assessment.Summary;
        StatusBar.Severity = assessment.Status switch
        {
            WslCoverageStatus.Enabled => InfoBarSeverity.Success,
            WslCoverageStatus.Disabled => InfoBarSeverity.Warning,
            WslCoverageStatus.QueryFailed or WslCoverageStatus.AccessDenied => InfoBarSeverity.Error,
            _ => InfoBarSeverity.Informational
        };
        DetailsList.ItemsSource = WslCoverageAssessor.Details(snapshot);
        NotesList.ItemsSource = assessment.Notes;
        UpdatedText.Text = $"Read at {snapshot.ReadAt.LocalDateTime:T}";
    }

    private async void OpenWindowsSecurity_Click(object sender, RoutedEventArgs e) => await LaunchAsync(WindowsSecurityFirewallUri);

    private async void OpenHyperVHelp_Click(object sender, RoutedEventArgs e) => await LaunchAsync(HyperVFirewallHelpUri);

    private async void OpenWslHelp_Click(object sender, RoutedEventArgs e) => await LaunchAsync(WslNetworkingHelpUri);

    private async Task LaunchAsync(string uri)
    {
        var opened = await Task.Run(() =>
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Could not open {uri}: {ex}");
                return false;
            }
        });
        if (!opened)
            UpdatedText.Text = $"Could not open {uri}.";
    }
}

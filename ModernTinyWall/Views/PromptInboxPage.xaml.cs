using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ModernTinyWall.Services;

namespace ModernTinyWall.Views;

public sealed partial class PromptInboxPage : Page
{
    private readonly FirewallPromptInbox _inbox = App.Services.GetRequiredService<FirewallPromptInbox>();

    public PromptInboxPage()
    {
        InitializeComponent();
        Loaded += (_, _) => Refresh();
    }

    private void Refresh()
    {
        Groups.ItemsSource = _inbox.Snapshot();
        Status.Text = "Select a group to review its oldest still-pending connection, or its latest observed blocked event.";
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Refresh();

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        _inbox.Clear();
        Refresh();
        Status.Text = "Inbox cleared. This does not resolve pending connections or change rules.";
    }

    private void Review_Click(object sender, RoutedEventArgs e)
    {
        Status.Text = Groups.SelectedItem is PromptInboxGroup group && App.MainWindow is MainWindow window
            ? window.QueueInboxReview(group)
            : "Select a group first.";
    }
}

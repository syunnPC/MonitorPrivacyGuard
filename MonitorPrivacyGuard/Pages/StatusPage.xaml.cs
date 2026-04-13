using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MonitorPrivacyGuard.Models;
using MonitorPrivacyGuard.Services;

namespace MonitorPrivacyGuard.Pages;

public sealed partial class StatusPage : Page
{
    public StatusPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ServiceLocator.Engine.SnapshotUpdated += Engine_SnapshotUpdated;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ServiceLocator.Engine.SnapshotUpdated -= Engine_SnapshotUpdated;
    }

    private void Engine_SnapshotUpdated(object? sender, EngineSnapshot snapshot)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            StatusListView.ItemsSource = snapshot.Windows;
            TrackedSummaryText.Text = LocalizedResources.Format("Status.TrackedSummaryFormat", snapshot.TrackedWindowCount);
            OverlaySummaryText.Text = LocalizedResources.Format("Status.OverlaySummaryFormat", snapshot.OverlayCount);
        });
    }
}

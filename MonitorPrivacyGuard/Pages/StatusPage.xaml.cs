using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MonitorPrivacyGuard.Models;
using MonitorPrivacyGuard.Services;

namespace MonitorPrivacyGuard.Pages;

public sealed partial class StatusPage : Page
{
    private const double VerticalSummaryMaxWidth = 520.0;

    public StatusPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ServiceLocator.Engine.SnapshotUpdated += EngineSnapshotUpdated;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ServiceLocator.Engine.SnapshotUpdated -= EngineSnapshotUpdated;
    }

    private void EngineSnapshotUpdated(object? sender, EngineSnapshot snapshot)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            StatusListView.ItemsSource = snapshot.Windows;
            TrackedSummaryText.Text = LocalizedResources.Format("Status.TrackedSummaryFormat", snapshot.TrackedWindowCount);
            OverlaySummaryText.Text = LocalizedResources.Format("Status.OverlaySummaryFormat", snapshot.OverlayCount);
        });
    }

    private void StatusLayoutGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _ = sender;
        SummaryPanel.Orientation = e.NewSize.Width < VerticalSummaryMaxWidth
            ? Orientation.Vertical
            : Orientation.Horizontal;
    }
}


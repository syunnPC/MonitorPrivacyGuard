using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MonitorPrivacyGuard.Models;
using MonitorPrivacyGuard.Services;

namespace MonitorPrivacyGuard.Pages;

public sealed partial class DashboardPage : Page
{
    private const double CompactDashboardActionsMaxWidth = 560.0;
    private const double TwoColumnStatsMinWidth = 560.0;
    private const double ThreeColumnStatsMinWidth = 860.0;

    private static readonly GridLength StarColumnWidth = new(1.0, GridUnitType.Star);
    private static readonly GridLength CollapsedColumnWidth = new(0.0);

    private bool _isLoading;

    public DashboardPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        _isLoading = true;
        try
        {
            ProtectionToggle.IsOn = ServiceLocator.Configuration.ProtectionEnabled;
            UpdateProtectionStatusText();
        }
        finally
        {
            _isLoading = false;
        }

        ServiceLocator.Engine.SnapshotUpdated += EngineSnapshotUpdated;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ServiceLocator.Engine.SnapshotUpdated -= EngineSnapshotUpdated;
    }

    public void UpdateFromSnapshot(EngineSnapshot snapshot)
    {
        RuleCountText.Text = $"{snapshot.RuleCount}";
        TrackedCountText.Text = $"{snapshot.TrackedWindowCount}";
        OverlayCountText.Text = $"{snapshot.OverlayCount}";

        LastErrorBar.IsOpen = !string.IsNullOrWhiteSpace(snapshot.LastError);
        LastErrorBar.Message = snapshot.LastError ?? string.Empty;
    }

    private void EngineSnapshotUpdated(object? sender, EngineSnapshot snapshot)
    {
        DispatcherQueue.TryEnqueue(() => UpdateFromSnapshot(snapshot));
    }

    private void ProtectionToggleToggled(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (_isLoading)
        {
            return;
        }

        ServiceLocator.Configuration.ProtectionEnabled = ProtectionToggle.IsOn;
        ServiceLocator.SaveAndApplyConfiguration();
        UpdateProtectionStatusText();
    }

    private void StatsGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _ = sender;
        int columnCount = e.NewSize.Width >= ThreeColumnStatsMinWidth
            ? 3
            : e.NewSize.Width >= TwoColumnStatsMinWidth
                ? 2
                : 1;

        ApplyStatsLayout(columnCount);
    }

    private void ApplyStatsLayout(int columnCount)
    {
        StatsColumn0.Width = StarColumnWidth;
        StatsColumn1.Width = columnCount >= 2 ? StarColumnWidth : CollapsedColumnWidth;
        StatsColumn2.Width = columnCount >= 3 ? StarColumnWidth : CollapsedColumnWidth;

        Grid.SetRow(RuleCountCard, 0);
        Grid.SetColumn(RuleCountCard, 0);
        Grid.SetColumnSpan(RuleCountCard, 1);

        Grid.SetRow(TrackedCountCard, columnCount == 1 ? 1 : 0);
        Grid.SetColumn(TrackedCountCard, columnCount == 1 ? 0 : 1);
        Grid.SetColumnSpan(TrackedCountCard, 1);

        Grid.SetRow(OverlayCountCard, columnCount == 3 ? 0 : columnCount);
        Grid.SetColumn(OverlayCountCard, columnCount == 3 ? 2 : 0);
        Grid.SetColumnSpan(OverlayCountCard, columnCount == 2 ? 2 : 1);
    }

    private void DashboardContentSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _ = sender;
        bool useCompactActions = e.NewSize.Width < CompactDashboardActionsMaxWidth;

        QuickActionsPanel.Orientation = useCompactActions ? Orientation.Vertical : Orientation.Horizontal;
        ProtectionGrid.ColumnSpacing = useCompactActions ? 0 : 16;
        Grid.SetRow(ProtectionToggle, useCompactActions ? 1 : 0);
        Grid.SetColumn(ProtectionToggle, useCompactActions ? 0 : 1);
        ProtectionToggle.HorizontalAlignment = useCompactActions ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    }

    private void EvaluateButtonClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        ServiceLocator.Engine.RequestEvaluation();
    }

    private void SaveButtonClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        ServiceLocator.SaveConfiguration();
        ServiceLocator.Log.Info("UI", LocalizedResources.GetString("Dashboard.Log.SettingsSaved"));
    }

    private void RefreshButtonClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        ServiceLocator.Configuration = ServiceLocator.ConfigurationStore.Load();

        _isLoading = true;
        try
        {
            ProtectionToggle.IsOn = ServiceLocator.Configuration.ProtectionEnabled;
            UpdateProtectionStatusText();
        }
        finally
        {
            _isLoading = false;
        }

        ServiceLocator.ApplyConfiguration();
        ServiceLocator.Log.Info("UI", LocalizedResources.GetString("Dashboard.Log.Reloaded"));
    }

    private void UpdateProtectionStatusText()
    {
        ProtectionStatusText.Text = ProtectionToggle.IsOn
            ? LocalizedResources.GetString("Dashboard.ProtectionStatus.Enabled")
            : LocalizedResources.GetString("Dashboard.ProtectionStatus.Stopped");
    }
}


using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MonitorPrivacyGuard.Models;
using MonitorPrivacyGuard.Services;

namespace MonitorPrivacyGuard.Pages;

public sealed partial class DashboardPage : Page
{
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

        ServiceLocator.Engine.SnapshotUpdated += Engine_SnapshotUpdated;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ServiceLocator.Engine.SnapshotUpdated -= Engine_SnapshotUpdated;
    }

    public void UpdateFromSnapshot(EngineSnapshot snapshot)
    {
        RuleCountText.Text = $"{snapshot.RuleCount}";
        TrackedCountText.Text = $"{snapshot.TrackedWindowCount}";
        OverlayCountText.Text = $"{snapshot.OverlayCount}";

        LastErrorBar.IsOpen = !string.IsNullOrWhiteSpace(snapshot.LastError);
        LastErrorBar.Message = snapshot.LastError ?? string.Empty;
    }

    private void Engine_SnapshotUpdated(object? sender, EngineSnapshot snapshot)
    {
        DispatcherQueue.TryEnqueue(() => UpdateFromSnapshot(snapshot));
    }

    private void ProtectionToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        ServiceLocator.Configuration.ProtectionEnabled = ProtectionToggle.IsOn;
        ServiceLocator.ApplyConfiguration();
        UpdateProtectionStatusText();
    }

    private void EvaluateButton_Click(object sender, RoutedEventArgs e)
    {
        ServiceLocator.Engine.RequestEvaluation();
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        ServiceLocator.SaveConfiguration();
        ServiceLocator.Log.Info("UI", LocalizedResources.GetString("Dashboard.Log.SettingsSaved"));
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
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

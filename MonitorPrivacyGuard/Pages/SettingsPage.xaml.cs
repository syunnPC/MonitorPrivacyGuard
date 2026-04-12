using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MonitorPrivacyGuard.Models;
using MonitorPrivacyGuard.Services;

namespace MonitorPrivacyGuard.Pages;

public sealed partial class SettingsPage : Page
{
    private static readonly int[] TrackingIntervals = [100, 150, 250, 500, 1000];

    private bool _isLoading;

    public SettingsPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        _isLoading = true;
        try
        {
            StartWithWindowsToggle.IsOn = ServiceLocator.Configuration.StartWithWindows;
            StartMinimizedToggle.IsOn = ServiceLocator.Configuration.StartMinimized;
            RunElevatedToggle.IsOn = ServiceLocator.Configuration.RunElevatedForHighIntegrityTargets;
            CloseBehaviorComboBox.SelectedIndex = ServiceLocator.Configuration.CloseButtonBehavior switch
            {
                CloseButtonBehavior.MinimizeToTray => 1,
                CloseButtonBehavior.ExitApplication => 2,
                _ => 0
            };
            TrackingSpeedComboBox.SelectedIndex = GetTrackingSpeedIndex(ServiceLocator.Configuration.TrackingIntervalMs);
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void StartupToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        ServiceLocator.Configuration.StartWithWindows = StartWithWindowsToggle.IsOn;
        ServiceLocator.Configuration.StartMinimized = StartMinimizedToggle.IsOn;
        ServiceLocator.SaveConfiguration();

        SettingsInfoBar.IsOpen = true;
    }

    private void RunElevatedToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        ServiceLocator.Configuration.RunElevatedForHighIntegrityTargets = RunElevatedToggle.IsOn;
        ServiceLocator.SaveConfiguration();

        SettingsInfoBar.IsOpen = true;
    }

    private void CloseBehaviorComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        ServiceLocator.Configuration.CloseButtonBehavior = CloseBehaviorComboBox.SelectedIndex switch
        {
            1 => CloseButtonBehavior.MinimizeToTray,
            2 => CloseButtonBehavior.ExitApplication,
            _ => CloseButtonBehavior.Ask
        };
        ServiceLocator.SaveConfiguration();

        SettingsInfoBar.IsOpen = true;
    }

    private void TrackingSpeedComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        int index = Math.Clamp(TrackingSpeedComboBox.SelectedIndex, 0, TrackingIntervals.Length - 1);
        int trackingInterval = TrackingIntervals[index];
        if (ServiceLocator.Configuration.TrackingIntervalMs == trackingInterval)
        {
            return;
        }

        ServiceLocator.Configuration.TrackingIntervalMs = trackingInterval;
        ServiceLocator.SaveAndApplyConfiguration();

        SettingsInfoBar.IsOpen = true;
    }

    private static int GetTrackingSpeedIndex(int trackingIntervalMs)
    {
        int bestIndex = 0;
        int bestDistance = int.MaxValue;
        for (int index = 0; index < TrackingIntervals.Length; index++)
        {
            int distance = Math.Abs(TrackingIntervals[index] - trackingIntervalMs);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                bestIndex = index;
            }
        }

        return bestIndex;
    }
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MonitorPrivacyGuard.Models;
using MonitorPrivacyGuard.Services;

namespace MonitorPrivacyGuard.Pages;

public sealed partial class SettingsPage : Page
{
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
            CloseBehaviorComboBox.SelectedIndex = ServiceLocator.Configuration.CloseButtonBehavior switch
            {
                CloseButtonBehavior.MinimizeToTray => 1,
                CloseButtonBehavior.ExitApplication => 2,
                _ => 0
            };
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
}

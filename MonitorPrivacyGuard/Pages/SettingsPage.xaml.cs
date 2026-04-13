using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MonitorPrivacyGuard.Models;
using MonitorPrivacyGuard.Services;

namespace MonitorPrivacyGuard.Pages;

public sealed partial class SettingsPage : Page
{
    private const double VerticalSettingsRowMaxWidth = 700.0;
    private const double StandardSettingEditorMaxWidth = 260.0;
    private const double TrackingTickRateMin = 0.5;
    private const double TrackingTickRateMax = 100.0;
    private const int TrackingIntervalMinMs = 10;
    private const int TrackingIntervalMaxMs = 2000;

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
            ThemeModeComboBox.SelectedIndex = GetThemeModeIndex(ServiceLocator.Configuration.ThemeMode);
            LanguageComboBox.SelectedIndex = GetLanguageIndex(ServiceLocator.Configuration.UiLanguageTag);
            TrackingTickRateNumberBox.Value = GetTrackingTickRate(ServiceLocator.Configuration.TrackingIntervalMs);
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void StartupToggleToggled(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (_isLoading)
        {
            return;
        }

        ServiceLocator.Configuration.StartWithWindows = StartWithWindowsToggle.IsOn;
        ServiceLocator.Configuration.StartMinimized = StartMinimizedToggle.IsOn;
        ServiceLocator.SaveConfiguration();

        ShowInfoBar("Settings.Info.SavedMessage");
    }

    private void RunElevatedToggleToggled(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (_isLoading)
        {
            return;
        }

        ServiceLocator.Configuration.RunElevatedForHighIntegrityTargets = RunElevatedToggle.IsOn;
        ServiceLocator.SaveConfiguration();

        ShowInfoBar("Settings.Info.SavedMessage");
    }

    private void CloseBehaviorComboBoxSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _ = sender;
        _ = e;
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

        ShowInfoBar("Settings.Info.SavedMessage");
    }

    private void ThemeModeComboBoxSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (_isLoading)
        {
            return;
        }

        AppThemeMode selectedThemeMode = GetThemeMode(ThemeModeComboBox.SelectedIndex);
        if (ServiceLocator.Configuration.ThemeMode == selectedThemeMode)
        {
            return;
        }

        ServiceLocator.Configuration.ThemeMode = selectedThemeMode;
        ServiceLocator.SaveConfiguration();

        ShowInfoBar("Settings.Info.ThemeChangedMessage");
    }

    private void LanguageComboBoxSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (_isLoading)
        {
            return;
        }

        string selectedLanguageTag = GetLanguageTag(LanguageComboBox.SelectedIndex);
        if (string.Equals(
            LocalizedResources.NormalizeLanguageTag(ServiceLocator.Configuration.UiLanguageTag),
            selectedLanguageTag,
            StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        ServiceLocator.Configuration.UiLanguageTag = selectedLanguageTag;
        LocalizedResources.ApplyLanguage(selectedLanguageTag);
        ServiceLocator.SaveConfiguration();

        ShowInfoBar("Settings.Info.LanguageChangedMessage", InfoBarSeverity.Informational);
    }

    private void TrackingTickRateNumberBoxValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        _ = sender;
        if (_isLoading || double.IsNaN(args.NewValue))
        {
            return;
        }

        double tickRate = Math.Clamp(args.NewValue, TrackingTickRateMin, TrackingTickRateMax);
        int trackingInterval = Math.Clamp((int)Math.Round(1000.0 / tickRate), TrackingIntervalMinMs, TrackingIntervalMaxMs);
        if (ServiceLocator.Configuration.TrackingIntervalMs == trackingInterval)
        {
            return;
        }

        ServiceLocator.Configuration.TrackingIntervalMs = trackingInterval;
        ServiceLocator.SaveAndApplyConfiguration();

        ShowInfoBar("Settings.Info.SavedMessage");
    }

    private void SettingsContentSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _ = sender;
        bool useVerticalRows = e.NewSize.Width < VerticalSettingsRowMaxWidth;

        ApplySettingRowLayout(StartWithWindowsRow, StartWithWindowsToggle, useVerticalRows);
        ApplySettingRowLayout(StartMinimizedRow, StartMinimizedToggle, useVerticalRows);
        ApplySettingRowLayout(RunElevatedRow, RunElevatedToggle, useVerticalRows);
        ApplySettingRowLayout(CloseBehaviorRow, CloseBehaviorComboBox, useVerticalRows);
        ApplySettingRowLayout(ThemeModeRow, ThemeModeComboBox, useVerticalRows);
        ApplySettingRowLayout(LanguageRow, LanguageComboBox, useVerticalRows);
        ApplySettingRowLayout(TrackingSpeedRow, TrackingTickRateNumberBox, useVerticalRows);
    }

    private static void ApplySettingRowLayout(Grid row, FrameworkElement editor, bool useVerticalLayout)
    {
        row.ColumnSpacing = useVerticalLayout ? 0 : 16;
        Grid.SetRow(editor, useVerticalLayout ? 1 : 0);
        Grid.SetColumn(editor, useVerticalLayout ? 0 : 1);
        Grid.SetColumnSpan(editor, useVerticalLayout ? 2 : 1);

        if (editor is ToggleSwitch)
        {
            editor.HorizontalAlignment = useVerticalLayout ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            return;
        }

        editor.HorizontalAlignment = HorizontalAlignment.Stretch;
        editor.MaxWidth = useVerticalLayout ? double.PositiveInfinity : StandardSettingEditorMaxWidth;
    }

    private void ShowInfoBar(string messageResourceKey, InfoBarSeverity severity = InfoBarSeverity.Success)
    {
        SettingsInfoBar.Severity = severity;
        SettingsInfoBar.Title = LocalizedResources.GetString("Settings.Info.Title");
        SettingsInfoBar.Message = LocalizedResources.GetString(messageResourceKey);
        SettingsInfoBar.IsOpen = true;
    }

    private static int GetThemeModeIndex(AppThemeMode themeMode)
    {
        return themeMode switch
        {
            AppThemeMode.Dark => 1,
            AppThemeMode.Light => 2,
            _ => 0
        };
    }

    private static AppThemeMode GetThemeMode(int selectedIndex)
    {
        return selectedIndex switch
        {
            1 => AppThemeMode.Dark,
            2 => AppThemeMode.Light,
            _ => AppThemeMode.System
        };
    }

    private static int GetLanguageIndex(string languageTag)
    {
        return string.Equals(
            LocalizedResources.NormalizeLanguageTag(languageTag),
            LocalizedResources.EnglishLanguageTag,
            StringComparison.OrdinalIgnoreCase)
            ? 1
            : 0;
    }

    private static string GetLanguageTag(int selectedIndex)
    {
        return selectedIndex == 1
            ? LocalizedResources.EnglishLanguageTag
            : LocalizedResources.JapaneseLanguageTag;
    }

    private static double GetTrackingTickRate(int trackingIntervalMs)
    {
        int clampedInterval = Math.Clamp(trackingIntervalMs, TrackingIntervalMinMs, TrackingIntervalMaxMs);
        return Math.Round(1000.0 / clampedInterval, 2);
    }
}


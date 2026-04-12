using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MonitorPrivacyGuard.Models;
using MonitorPrivacyGuard.Services;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace MonitorPrivacyGuard;

public sealed partial class MainWindow : Window
{
    private readonly GuardLogService _log = new();
    private readonly ConfigurationStore _configurationStore;
    private readonly NativeProtectionEngine _engine;
    private readonly NotificationAreaService _notificationAreaService;
    private readonly ObservableCollection<GuardLogEntry> _logEntries = [];
    private readonly IntPtr _hwnd;
    private readonly AppWindow _appWindow;

    private GuardConfiguration _configuration;
    private bool _isLoading;
    private bool _allowClose;

    public MainWindow()
    {
        InitializeComponent();

        _configurationStore = new ConfigurationStore(_log);
        _configuration = _configurationStore.Load();
        _engine = new NativeProtectionEngine(_log);
        _notificationAreaService = new NotificationAreaService();

        _hwnd = WindowNative.GetWindowHandle(this);
        WindowId windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);
        _appWindow.Title = "Monitor Privacy Guard";
        _appWindow.Resize(new Windows.Graphics.SizeInt32(1180, 780));
        _appWindow.Closing += AppWindow_Closing;

        _engine.SnapshotUpdated += Engine_SnapshotUpdated;
        _log.EntryWritten += Log_EntryWritten;
        _notificationAreaService.ShowRequested += (_, _) => ShowFromTray();
        _notificationAreaService.ToggleProtectionRequested += (_, _) => ToggleProtectionFromTray();
        _notificationAreaService.ExitRequested += (_, _) => ExitApplication();

        LogListView.ItemsSource = _logEntries;
        LoadConfigurationIntoUi();
        RefreshScreens();
        RefreshRunningApps();
        _engine.Start(_configuration);
    }

    private void ProtectionToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        _configuration.ProtectionEnabled = ProtectionToggle.IsOn;
        _notificationAreaService.SetProtectionEnabled(_configuration.ProtectionEnabled);
        _engine.UpdateConfiguration(_configuration);
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        SaveConfiguration();
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        _configuration = _configurationStore.Load();
        LoadConfigurationIntoUi();
        RefreshScreens();
        RefreshRunningApps();
        _engine.UpdateConfiguration(_configuration);
        _log.Info("UI", "設定と表示情報を再読み込みしました");
    }

    private void RefreshRunningAppsButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshRunningApps();
    }

    private void RunningAppsComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RunningAppsComboBox.SelectedItem is RunningWindowInfo window)
        {
            DisplayNameTextBox.Text = window.DisplayName;
            ExePathTextBox.Text = window.ExecutablePath;
        }
    }

    private void UseRunningAppButton_Click(object sender, RoutedEventArgs e)
    {
        if (RunningAppsComboBox.SelectedItem is RunningWindowInfo window)
        {
            DisplayNameTextBox.Text = window.DisplayName;
            ExePathTextBox.Text = window.ExecutablePath;
        }
    }

    private async void BrowseExeButton_Click(object sender, RoutedEventArgs e)
    {
        FileOpenPicker picker = new()
        {
            SuggestedStartLocation = PickerLocationId.ComputerFolder
        };

        picker.FileTypeFilter.Add(".exe");
        InitializeWithWindow.Initialize(picker, _hwnd);

        Windows.Storage.StorageFile? file = await picker.PickSingleFileAsync();
        if (file is not null)
        {
            ExePathTextBox.Text = file.Path;
            if (string.IsNullOrWhiteSpace(DisplayNameTextBox.Text))
            {
                DisplayNameTextBox.Text = Path.GetFileNameWithoutExtension(file.Path);
            }
        }
    }

    private void NewRuleButton_Click(object sender, RoutedEventArgs e)
    {
        RulesListView.SelectedItem = null;
        DisplayNameTextBox.Text = string.Empty;
        ExePathTextBox.Text = string.Empty;
        ListModeComboBox.SelectedIndex = 1;
        EffectTypeComboBox.SelectedIndex = 0;
        ColorTextBox.Text = "#101010";
        OpacitySlider.Value = 230;
        ScreenListView.SelectedItems.Clear();
    }

    private void DeleteRuleButton_Click(object sender, RoutedEventArgs e)
    {
        if (RulesListView.SelectedItem is not AppRule selectedRule)
        {
            return;
        }

        _configuration.Rules.Remove(selectedRule);
        RulesListView.SelectedItem = null;
        RefreshRules();
        SaveConfiguration();
        _engine.UpdateConfiguration(_configuration);
    }

    private void ApplyRuleButton_Click(object sender, RoutedEventArgs e)
    {
        string executablePath = ExePathTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            _log.Warning("UI", "実行ファイルが指定されていません");
            return;
        }

        AppRule rule = RulesListView.SelectedItem as AppRule ?? new AppRule();
        rule.DisplayName = string.IsNullOrWhiteSpace(DisplayNameTextBox.Text)
            ? Path.GetFileNameWithoutExtension(executablePath)
            : DisplayNameTextBox.Text.Trim();
        rule.ExecutablePath = executablePath;
        rule.ListMode = ListModeComboBox.SelectedIndex == 0 ? ListMode.Whitelist : ListMode.Blacklist;
        rule.EffectType = (EffectType)Math.Max(0, EffectTypeComboBox.SelectedIndex);
        rule.EffectParameters.SolidColor = string.IsNullOrWhiteSpace(ColorTextBox.Text) ? "#101010" : ColorTextBox.Text.Trim();
        rule.EffectParameters.Opacity = (byte)Math.Clamp((int)Math.Round(OpacitySlider.Value), 0, 255);
        rule.TargetScreens = ScreenListView.SelectedItems.OfType<ScreenDescriptor>()
            .Select(screen => screen.ScreenId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!_configuration.Rules.Contains(rule))
        {
            _configuration.Rules.Add(rule);
        }

        RefreshRules();
        RulesListView.SelectedItem = rule;
        SaveConfiguration();
        _engine.UpdateConfiguration(_configuration);
    }

    private void EvaluateButton_Click(object sender, RoutedEventArgs e)
    {
        _engine.RequestEvaluation();
    }

    private void RulesListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RulesListView.SelectedItem is AppRule rule)
        {
            LoadRuleIntoEditor(rule);
        }
    }

    private void OpacitySlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (OpacityLabel is not null)
        {
            OpacityLabel.Text = $"不透明度: {(int)Math.Round(e.NewValue)}";
        }
    }

    private void Engine_SnapshotUpdated(object? sender, EngineSnapshot snapshot)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            RuleCountBar.Message = $"{snapshot.RuleCount}";
            TrackedCountBar.Message = $"{snapshot.TrackedWindowCount}";
            OverlayCountBar.Message = $"{snapshot.OverlayCount}";
            StatusListView.ItemsSource = snapshot.Windows;

            LastErrorBar.IsOpen = !string.IsNullOrWhiteSpace(snapshot.LastError);
            LastErrorBar.Message = snapshot.LastError ?? string.Empty;
        });
    }

    private void Log_EntryWritten(object? sender, GuardLogEntry entry)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            _logEntries.Insert(0, entry);
            while (_logEntries.Count > 500)
            {
                _logEntries.RemoveAt(_logEntries.Count - 1);
            }
        });
    }

    private void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_allowClose)
        {
            return;
        }

        args.Cancel = true;
        _ = ShellNativeMethods.ShowWindow(_hwnd, ShellNativeMethods.SwHide);
    }

    private void LoadConfigurationIntoUi()
    {
        _isLoading = true;
        try
        {
            ProtectionToggle.IsOn = _configuration.ProtectionEnabled;
            _notificationAreaService.SetProtectionEnabled(_configuration.ProtectionEnabled);
            RefreshRules();
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void LoadRuleIntoEditor(AppRule rule)
    {
        DisplayNameTextBox.Text = rule.DisplayName;
        ExePathTextBox.Text = rule.ExecutablePath;
        ListModeComboBox.SelectedIndex = rule.ListMode == ListMode.Whitelist ? 0 : 1;
        EffectTypeComboBox.SelectedIndex = (int)rule.EffectType;
        ColorTextBox.Text = rule.EffectParameters.SolidColor;
        OpacitySlider.Value = rule.EffectParameters.Opacity;
        ScreenListView.SelectedItems.Clear();

        foreach (ScreenDescriptor screen in ScreenListView.Items.OfType<ScreenDescriptor>())
        {
            if (rule.TargetScreens.Contains(screen.ScreenId, StringComparer.OrdinalIgnoreCase))
            {
                ScreenListView.SelectedItems.Add(screen);
            }
        }
    }

    private void RefreshRules()
    {
        AppRule? selectedRule = RulesListView.SelectedItem as AppRule;
        RulesListView.ItemsSource = null;
        RulesListView.ItemsSource = _configuration.Rules;

        if (selectedRule is not null && _configuration.Rules.Contains(selectedRule))
        {
            RulesListView.SelectedItem = selectedRule;
        }
    }

    private void RefreshRunningApps()
    {
        RunningAppsComboBox.ItemsSource = _engine.GetRunningWindows();
    }

    private void RefreshScreens()
    {
        IReadOnlyList<ScreenDescriptor> screens = _engine.GetScreens();
        ScreenListView.ItemsSource = screens;
        ScreensOverviewListView.ItemsSource = screens;

        if (RulesListView.SelectedItem is AppRule rule)
        {
            LoadRuleIntoEditor(rule);
        }
    }

    private void SaveConfiguration()
    {
        _configurationStore.Save(_configuration);
    }

    private void ShowFromTray()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            _ = ShellNativeMethods.ShowWindow(_hwnd, ShellNativeMethods.SwShowNoActivate);
            _appWindow.Show();
        });
    }

    private void ToggleProtectionFromTray()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            ProtectionToggle.IsOn = !ProtectionToggle.IsOn;
        });
    }

    private void ExitApplication()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            _allowClose = true;
            SaveConfiguration();
            _engine.Dispose();
            _notificationAreaService.Dispose();
            Close();
        });
    }
}

using System;
using System.Linq;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MonitorPrivacyGuard.Models;
using MonitorPrivacyGuard.Pages;
using MonitorPrivacyGuard.Services;
using WinRT.Interop;

namespace MonitorPrivacyGuard;

public sealed partial class MainWindow : Window
{
    private static readonly SolidColorBrush s_protectingBrush = new(Windows.UI.Color.FromArgb(255, 76, 175, 80));
    private static readonly SolidColorBrush s_stoppedBrush = new(Windows.UI.Color.FromArgb(255, 158, 158, 158));

    private readonly GuardLogService _log = new();
    private readonly ConfigurationStore _configurationStore;
    private readonly NativeProtectionEngine _engine;
    private readonly ElevatedOverlayHelperLauncher _elevatedOverlayHelperLauncher;
    private readonly NotificationAreaService _notificationAreaService;
    private readonly IntPtr _hwnd;
    private readonly AppWindow _appWindow;

    private bool _allowClose;
    private bool _isCloseDecisionDialogOpen;

    public MainWindow(string launchArguments)
    {
        _configurationStore = new ConfigurationStore(_log);
        GuardConfiguration configuration = _configurationStore.Load();

        InitializeComponent();
        LocalizedResources.ApplyLanguage(configuration.UiLanguageTag);

        _engine = new NativeProtectionEngine(_log, NativeIntegrityFilter.MediumOrLower);
        _elevatedOverlayHelperLauncher = new ElevatedOverlayHelperLauncher(_log);
        _engine.AdditionalSnapshotProvider = _elevatedOverlayHelperLauncher.GetLatestSnapshot;
        _notificationAreaService = new NotificationAreaService();

        _hwnd = WindowNative.GetWindowHandle(this);
        App.RegisterMainWindowHandle(_hwnd);

        WindowId windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);
        _appWindow.Title = LocalizedResources.GetString("App.DisplayName");
        _appWindow.Resize(new Windows.Graphics.SizeInt32(1280, 820));
        _appWindow.Closing += AppWindowClosing;
        ApplyTheme(configuration.ThemeMode);
        ShouldStartMinimized = configuration.StartMinimized ||
            HasStartMinimizedArgument(launchArguments);

        // カスタムタイトルバーの設定
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        // サービスロケータへ登録
        ServiceLocator.Initialize(_log, _configurationStore, _engine, configuration);
        ServiceLocator.ConfigurationChanged += ServiceLocatorConfigurationChanged;

        // 通知領域イベント
        _notificationAreaService.ShowRequested += (_, _) => ShowFromTray();
        _notificationAreaService.ToggleProtectionRequested += (_, _) => ToggleProtectionFromTray();
        _notificationAreaService.RuleToggleRequested += (_, ruleId) => ToggleRuleFromTray(ruleId);
        _notificationAreaService.ExitRequested += (_, _) => ExitApplication();
        _notificationAreaService.SetConfiguration(configuration);

        // スナップショット更新で保護状態インジケータを反映
        _engine.SnapshotUpdated += EngineSnapshotUpdated;

        // エンジン開始
        _engine.Start(configuration);
        _elevatedOverlayHelperLauncher.ApplyConfiguration(configuration);
        StartupRegistrationService.Apply(configuration, _log);

        // デフォルトページへ遷移
        NavView.SelectedItem = NavView.MenuItems[0];
        ContentFrame.Navigate(typeof(DashboardPage));

        UpdateProtectionIndicator(configuration.ProtectionEnabled);
    }

    public bool ShouldStartMinimized { get; }

    public void MinimizeToTray()
    {
        _ = ShellNativeMethods.ShowWindow(_hwnd, ShellNativeMethods.SwHide);
    }

    public void ActivateFromExternalInstance()
    {
        ShowFromTray();
    }

    private void NavViewItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.IsSettingsInvoked)
        {
            ContentFrame.Navigate(typeof(SettingsPage));
            return;
        }

        if (args.InvokedItemContainer is not NavigationViewItem item)
        {
            return;
        }

        string tag = item.Tag?.ToString() ?? string.Empty;
        Type? pageType = tag switch
        {
            "Dashboard" => typeof(DashboardPage),
            "Rules" => typeof(RulesPage),
            "Monitors" => typeof(MonitorsPage),
            "Status" => typeof(StatusPage),
            "Log" => typeof(LogPage),
            "Settings" => typeof(SettingsPage),
            _ => null
        };

        if (pageType is not null && ContentFrame.CurrentSourcePageType != pageType)
        {
            ContentFrame.Navigate(pageType);
        }
    }

    private void EngineSnapshotUpdated(object? sender, EngineSnapshot snapshot)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            bool isProtecting = ServiceLocator.Configuration.ProtectionEnabled;
            UpdateProtectionIndicator(isProtecting);
            _notificationAreaService.SetStatus(snapshot);
        });
    }

    private void UpdateProtectionIndicator(bool isProtecting)
    {
        ProtectionIndicator.Fill = isProtecting
            ? s_protectingBrush
            : s_stoppedBrush;
        ProtectionIndicatorText.Text = isProtecting
            ? LocalizedResources.GetString("MainWindow.ProtectionState.Protecting")
            : LocalizedResources.GetString("MainWindow.ProtectionState.Stopped");
    }

    private void ApplyTheme(AppThemeMode themeMode)
    {
        if (Content is not FrameworkElement rootElement)
        {
            return;
        }

        rootElement.RequestedTheme = themeMode switch
        {
            AppThemeMode.Dark => ElementTheme.Dark,
            AppThemeMode.Light => ElementTheme.Light,
            _ => ElementTheme.Default
        };
    }

    private void AppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_allowClose)
        {
            return;
        }

        if (ServiceLocator.Configuration.CloseButtonBehavior == CloseButtonBehavior.MinimizeToTray)
        {
            args.Cancel = true;
            MinimizeToTray();
            return;
        }

        if (ServiceLocator.Configuration.CloseButtonBehavior == CloseButtonBehavior.ExitApplication)
        {
            PrepareForExit();
            return;
        }

        args.Cancel = true;
        ShowCloseDecisionDialog();
    }

    private void ShowFromTray()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            _ = ShellNativeMethods.ShowWindow(_hwnd, ShellNativeMethods.SwRestore);
            _appWindow.Show();
            Activate();
        });
    }

    private void ToggleProtectionFromTray()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            ServiceLocator.Configuration.ProtectionEnabled = !ServiceLocator.Configuration.ProtectionEnabled;
            ServiceLocator.SaveAndApplyConfiguration();
            UpdateProtectionIndicator(ServiceLocator.Configuration.ProtectionEnabled);
        });
    }

    private void ToggleRuleFromTray(string ruleId)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            AppRule? rule = ServiceLocator.Configuration.Rules
                .FirstOrDefault(rule => string.Equals(rule.RuleId, ruleId, StringComparison.OrdinalIgnoreCase));
            if (rule is null)
            {
                return;
            }

            rule.Enabled = !rule.Enabled;
            ServiceLocator.SaveAndApplyConfiguration();
        });
    }

    private void ServiceLocatorConfigurationChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            LocalizedResources.ApplyLanguage(ServiceLocator.Configuration.UiLanguageTag);
            _appWindow.Title = LocalizedResources.GetString("App.DisplayName");
            ApplyTheme(ServiceLocator.Configuration.ThemeMode);
            _notificationAreaService.SetConfiguration(ServiceLocator.Configuration);
            UpdateProtectionIndicator(ServiceLocator.Configuration.ProtectionEnabled);
            _elevatedOverlayHelperLauncher.ApplyConfiguration(ServiceLocator.Configuration);
        });
    }

    private async void ShowCloseDecisionDialog()
    {
        if (_isCloseDecisionDialogOpen)
        {
            return;
        }

        _isCloseDecisionDialogOpen = true;
        try
        {
            CheckBox rememberChoiceCheckBox = new()
            {
                Content = LocalizedResources.GetString("MainWindow.CloseDialog.RememberChoice")
            };

            StackPanel content = new()
            {
                Spacing = 12
            };
            content.Children.Add(new TextBlock
            {
                Text = LocalizedResources.GetString("MainWindow.CloseDialog.Description"),
                TextWrapping = TextWrapping.Wrap
            });
            content.Children.Add(rememberChoiceCheckBox);

            ContentDialog dialog = new()
            {
                XamlRoot = ContentFrame.XamlRoot,
                Title = LocalizedResources.GetString("MainWindow.CloseDialog.Title"),
                Content = content,
                PrimaryButtonText = LocalizedResources.GetString("MainWindow.CloseDialog.PrimaryButton"),
                SecondaryButtonText = LocalizedResources.GetString("MainWindow.CloseDialog.SecondaryButton"),
                CloseButtonText = LocalizedResources.GetString("MainWindow.CloseDialog.CancelButton"),
                DefaultButton = ContentDialogButton.Primary
            };

            ContentDialogResult result = await dialog.ShowAsync();
            if (result == ContentDialogResult.None)
            {
                return;
            }

            CloseButtonBehavior selectedBehavior = result == ContentDialogResult.Primary
                ? CloseButtonBehavior.MinimizeToTray
                : CloseButtonBehavior.ExitApplication;

            if (rememberChoiceCheckBox.IsChecked == true)
            {
                ServiceLocator.Configuration.CloseButtonBehavior = selectedBehavior;
                ServiceLocator.SaveConfiguration();
            }

            if (selectedBehavior == CloseButtonBehavior.MinimizeToTray)
            {
                MinimizeToTray();
                return;
            }

            ExitApplication();
        }
        finally
        {
            _isCloseDecisionDialogOpen = false;
        }
    }

    private void PrepareForExit()
    {
        _allowClose = true;
        ServiceLocator.ConfigurationChanged -= ServiceLocatorConfigurationChanged;
        _configurationStore.Save(ServiceLocator.Configuration);
        _engine.Dispose();
        _elevatedOverlayHelperLauncher.Dispose();
        _notificationAreaService.Dispose();
        App.ReleaseMainInstance();
    }

    private void ExitApplication()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            PrepareForExit();
            Close();
        });
    }

    private static bool HasStartMinimizedArgument(string launchArguments)
    {
        if (Environment.GetCommandLineArgs()
            .Skip(1)
            .Any(argument => string.Equals(argument, StartupRegistrationService.StartMinimizedArgument, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(launchArguments))
        {
            return false;
        }

        return launchArguments
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(argument => string.Equals(argument, StartupRegistrationService.StartMinimizedArgument, StringComparison.OrdinalIgnoreCase));
    }
}


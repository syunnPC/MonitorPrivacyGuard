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
        InitializeComponent();

        _configurationStore = new ConfigurationStore(_log);
        GuardConfiguration configuration = _configurationStore.Load();
        _engine = new NativeProtectionEngine(_log, NativeIntegrityFilter.MediumOrLower);
        _elevatedOverlayHelperLauncher = new ElevatedOverlayHelperLauncher(_log);
        _notificationAreaService = new NotificationAreaService();

        _hwnd = WindowNative.GetWindowHandle(this);
        App.RegisterMainWindowHandle(_hwnd);

        WindowId windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);
        _appWindow.Title = "Monitor Privacy Guard";
        _appWindow.Resize(new Windows.Graphics.SizeInt32(1280, 820));
        _appWindow.Closing += AppWindow_Closing;
        ShouldStartMinimized = configuration.StartMinimized ||
            launchArguments.Contains(StartupRegistrationService.StartMinimizedArgument, StringComparison.OrdinalIgnoreCase);

        // カスタムタイトルバーの設定
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        // サービスロケータへ登録
        ServiceLocator.Initialize(_log, _configurationStore, _engine, configuration);
        ServiceLocator.ConfigurationChanged += ServiceLocator_ConfigurationChanged;

        // 通知領域イベント
        _notificationAreaService.ShowRequested += (_, _) => ShowFromTray();
        _notificationAreaService.ToggleProtectionRequested += (_, _) => ToggleProtectionFromTray();
        _notificationAreaService.RuleToggleRequested += (_, ruleId) => ToggleRuleFromTray(ruleId);
        _notificationAreaService.ExitRequested += (_, _) => ExitApplication();
        _notificationAreaService.SetConfiguration(configuration);

        // スナップショット更新で保護状態インジケータを反映
        _engine.SnapshotUpdated += Engine_SnapshotUpdated;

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

    private void NavView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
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
            "Screens" => typeof(ScreensPage),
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

    private void Engine_SnapshotUpdated(object? sender, EngineSnapshot snapshot)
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
            ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 76, 175, 80))
            : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 158, 158, 158));
        ProtectionIndicatorText.Text = isProtecting ? "保護中" : "停止中";
    }

    private void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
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

    private void ServiceLocator_ConfigurationChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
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
                Content = "今後この確認を表示しない"
            };

            StackPanel content = new()
            {
                Spacing = 12
            };
            content.Children.Add(new TextBlock
            {
                Text = "設定画面だけを閉じて保護をバックグラウンドで継続するか、Monitor Privacy Guard を完全に終了するかを選択してください。",
                TextWrapping = TextWrapping.Wrap
            });
            content.Children.Add(rememberChoiceCheckBox);

            ContentDialog dialog = new()
            {
                XamlRoot = ContentFrame.XamlRoot,
                Title = "閉じるボタンの動作",
                Content = content,
                PrimaryButtonText = "タスクトレイに最小化",
                SecondaryButtonText = "完全に終了",
                CloseButtonText = "キャンセル",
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
        ServiceLocator.ConfigurationChanged -= ServiceLocator_ConfigurationChanged;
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
}

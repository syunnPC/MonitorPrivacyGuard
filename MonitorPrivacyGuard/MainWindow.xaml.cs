using System;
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
    private readonly NotificationAreaService _notificationAreaService;
    private readonly IntPtr _hwnd;
    private readonly AppWindow _appWindow;

    private bool _allowClose;

    public MainWindow()
    {
        InitializeComponent();

        _configurationStore = new ConfigurationStore(_log);
        GuardConfiguration configuration = _configurationStore.Load();
        _engine = new NativeProtectionEngine(_log);
        _notificationAreaService = new NotificationAreaService();

        _hwnd = WindowNative.GetWindowHandle(this);
        App.RegisterMainWindowHandle(_hwnd);

        WindowId windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);
        _appWindow.Title = "Monitor Privacy Guard";
        _appWindow.Resize(new Windows.Graphics.SizeInt32(1280, 820));
        _appWindow.Closing += AppWindow_Closing;

        // カスタムタイトルバーの設定
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        // サービスロケータへ登録
        ServiceLocator.Initialize(_log, _configurationStore, _engine, configuration);

        // 通知領域イベント
        _notificationAreaService.ShowRequested += (_, _) => ShowFromTray();
        _notificationAreaService.ToggleProtectionRequested += (_, _) => ToggleProtectionFromTray();
        _notificationAreaService.ExitRequested += (_, _) => ExitApplication();
        _notificationAreaService.SetProtectionEnabled(configuration.ProtectionEnabled);

        // スナップショット更新で保護状態インジケータを反映
        _engine.SnapshotUpdated += Engine_SnapshotUpdated;

        // エンジン開始
        _engine.Start(configuration);

        // デフォルトページへ遷移
        NavView.SelectedItem = NavView.MenuItems[0];
        ContentFrame.Navigate(typeof(DashboardPage));

        UpdateProtectionIndicator(configuration.ProtectionEnabled);
    }

    private void NavView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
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

        args.Cancel = true;
        _ = ShellNativeMethods.ShowWindow(_hwnd, ShellNativeMethods.SwHide);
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
            ServiceLocator.Configuration.ProtectionEnabled = !ServiceLocator.Configuration.ProtectionEnabled;
            _engine.UpdateConfiguration(ServiceLocator.Configuration);
            _notificationAreaService.SetProtectionEnabled(ServiceLocator.Configuration.ProtectionEnabled);
            UpdateProtectionIndicator(ServiceLocator.Configuration.ProtectionEnabled);
        });
    }

    private void ExitApplication()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            _allowClose = true;
            _configurationStore.Save(ServiceLocator.Configuration);
            _engine.Dispose();
            _notificationAreaService.Dispose();
            Close();
        });
    }
}

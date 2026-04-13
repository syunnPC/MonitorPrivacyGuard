using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using MonitorPrivacyGuard.Models;
using MonitorPrivacyGuard.Services;

namespace MonitorPrivacyGuard.Pages;

public sealed partial class MonitorsPage : Page
{
    private static readonly Windows.UI.Color[] s_monitorColors =
    [
        Windows.UI.Color.FromArgb(180, 96, 165, 250),   // Blue
        Windows.UI.Color.FromArgb(180, 74, 222, 128),    // Green
        Windows.UI.Color.FromArgb(180, 251, 191, 36),    // Amber
        Windows.UI.Color.FromArgb(180, 248, 113, 113),   // Red
        Windows.UI.Color.FromArgb(180, 192, 132, 252),   // Purple
        Windows.UI.Color.FromArgb(180, 45, 212, 191),    // Teal
    ];

    private IReadOnlyList<MonitorDescriptor> _currentMonitors = [];

    public MonitorsPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        RefreshMonitors();
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshMonitors();
    }

    private void MonitorMapCanvas_Loaded(object sender, RoutedEventArgs e)
    {
        DrawMonitorMap(_currentMonitors);
    }

    private void MonitorMapCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        DrawMonitorMap(_currentMonitors);
    }

    private void RefreshMonitors()
    {
        IReadOnlyList<MonitorDescriptor> screens = ServiceLocator.Engine.GetMonitors();
        _currentMonitors = screens;
        MonitorsListView.ItemsSource = screens;
        DrawMonitorMap(screens);
    }

    private void DrawMonitorMap(IReadOnlyList<MonitorDescriptor> screens)
    {
        MonitorMapCanvas.Children.Clear();

        if (screens.Count == 0)
        {
            return;
        }

        // 全モニターの境界ボックスを算出
        int minX = screens.Min(s => s.Bounds.Left);
        int minY = screens.Min(s => s.Bounds.Top);
        int maxX = screens.Max(s => s.Bounds.Right);
        int maxY = screens.Max(s => s.Bounds.Bottom);
        int totalWidth = maxX - minX;
        int totalHeight = maxY - minY;

        if (totalWidth <= 0 || totalHeight <= 0)
        {
            return;
        }

        // Canvas の利用可能サイズに合わせてスケーリング
        double canvasWidth = Math.Max(MonitorMapCanvas.ActualWidth, 600);
        double canvasHeight = Math.Max(MonitorMapCanvas.ActualHeight, 160);
        double scaleX = (canvasWidth - 20) / totalWidth;
        double scaleY = (canvasHeight - 20) / totalHeight;
        double scale = Math.Min(scaleX, scaleY);

        // 中央寄せオフセット
        double scaledTotalWidth = totalWidth * scale;
        double scaledTotalHeight = totalHeight * scale;
        double offsetX = (canvasWidth - scaledTotalWidth) / 2;
        double offsetY = (canvasHeight - scaledTotalHeight) / 2;

        for (int i = 0; i < screens.Count; i++)
        {
            MonitorDescriptor screen = screens[i];
            double x = (screen.Bounds.Left - minX) * scale + offsetX;
            double y = (screen.Bounds.Top - minY) * scale + offsetY;
            double w = screen.Bounds.Width * scale;
            double h = screen.Bounds.Height * scale;

            Windows.UI.Color color = s_monitorColors[i % s_monitorColors.Length];

            // 背景矩形
            Rectangle rect = new()
            {
                Width = Math.Max(1, w - 4),
                Height = Math.Max(1, h - 4),
                Fill = new SolidColorBrush(color),
                RadiusX = 6,
                RadiusY = 6,
                Stroke = new SolidColorBrush(Windows.UI.Color.FromArgb(255, color.R, color.G, color.B)),
                StrokeThickness = 2
            };

            Canvas.SetLeft(rect, x + 2);
            Canvas.SetTop(rect, y + 2);
            MonitorMapCanvas.Children.Add(rect);

            Grid labelHost = new()
            {
                Width = Math.Max(1, w - 4),
                Height = Math.Max(1, h - 4)
            };

            StackPanel label = new()
            {
                Spacing = 2,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            TextBlock nameText = new()
            {
                Text = screen.DeviceName,
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Colors.White),
                HorizontalAlignment = HorizontalAlignment.Center
            };

            TextBlock resText = new()
            {
                Text = $"{screen.Bounds.Width}×{screen.Bounds.Height}",
                FontSize = 11,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(200, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Center
            };

            if (screen.IsPrimary)
            {
                TextBlock primaryText = new()
                {
                    Text = LocalizedResources.GetString("Monitors.PrimaryMarker"),
                    FontSize = 10,
                    Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(220, 255, 255, 255)),
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                label.Children.Add(primaryText);
            }

            label.Children.Add(nameText);
            label.Children.Add(resText);
            labelHost.Children.Add(label);

            Canvas.SetLeft(labelHost, x + 2);
            Canvas.SetTop(labelHost, y + 2);
            MonitorMapCanvas.Children.Add(labelHost);
        }
    }
}

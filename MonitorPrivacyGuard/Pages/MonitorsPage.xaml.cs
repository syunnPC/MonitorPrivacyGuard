using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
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

    private void RefreshButtonClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        RefreshMonitors();
    }

    private void MonitorMapCanvasLoaded(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        DrawMonitorMap(_currentMonitors.Where(screen => screen.IsConnected).ToList());
    }

    private void MonitorMapCanvasSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        DrawMonitorMap(_currentMonitors.Where(screen => screen.IsConnected).ToList());
    }

    private void RefreshMonitors()
    {
        IReadOnlyList<MonitorDescriptor> screens = ServiceLocator.GetMonitors();
        _currentMonitors = screens;
        MonitorsListView.ItemsSource = screens;
        DrawMonitorMap(screens.Where(screen => screen.IsConnected).ToList());
    }

    private void MonitorNameTextBoxLostFocus(object sender, RoutedEventArgs e)
    {
        _ = e;
        SaveMonitorName(sender);
    }

    private void MonitorNameTextBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter)
        {
            return;
        }

        SaveMonitorName(sender);
        e.Handled = true;
    }

    private void MonitorNameSaveButtonClick(object sender, RoutedEventArgs e)
    {
        _ = e;
        if (sender is not DependencyObject source)
        {
            return;
        }

        TextBox? textBox = FindDescendantTextBox(GetTemplateRoot(source));
        if (textBox is not null)
        {
            SaveMonitorName(textBox);
        }
    }

    private void SaveMonitorName(object sender)
    {
        if (sender is not FrameworkElement { DataContext: MonitorDescriptor monitor } ||
            sender is not TextBox textBox)
        {
            return;
        }

        if (string.Equals(textBox.Text.Trim(), monitor.DeviceName, StringComparison.Ordinal))
        {
            return;
        }

        ServiceLocator.SetMonitorDisplayName(monitor, textBox.Text);
        RefreshMonitors();
    }

    private static DependencyObject GetTemplateRoot(DependencyObject source)
    {
        DependencyObject current = source;
        while (VisualTreeHelper.GetParent(current) is DependencyObject parent)
        {
            if (parent is ListViewItem)
            {
                return parent;
            }

            current = parent;
        }

        return current;
    }

    private static TextBox? FindDescendantTextBox(DependencyObject parent)
    {
        int childCount = VisualTreeHelper.GetChildrenCount(parent);
        for (int index = 0; index < childCount; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            if (child is TextBox textBox)
            {
                return textBox;
            }

            TextBox? descendantTextBox = FindDescendantTextBox(child);
            if (descendantTextBox is not null)
            {
                return descendantTextBox;
            }
        }

        return null;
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
        double canvasWidth = MonitorMapCanvas.ActualWidth > 0 ? MonitorMapCanvas.ActualWidth : 600;
        double canvasHeight = MonitorMapCanvas.ActualHeight > 0 ? MonitorMapCanvas.ActualHeight : 160;
        double scaleX = Math.Max(1, canvasWidth - 20) / totalWidth;
        double scaleY = Math.Max(1, canvasHeight - 20) / totalHeight;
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

            if (screen.IsDuplicateSource)
            {
                TextBlock duplicateSourceText = new()
                {
                    Text = LocalizedResources.GetString("Monitors.DuplicateSourceMarker"),
                    FontSize = 10,
                    Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(220, 255, 255, 255)),
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                label.Children.Add(duplicateSourceText);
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


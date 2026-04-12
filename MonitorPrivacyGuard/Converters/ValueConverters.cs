using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using MonitorPrivacyGuard.Models;

namespace MonitorPrivacyGuard.Converters;

/// <summary>
/// bool (Enabled) を有効/無効の色ブラシに変換する。
/// </summary>
public sealed class BoolToEnabledBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush s_enabledBrush = new(Windows.UI.Color.FromArgb(255, 76, 175, 80));
    private static readonly SolidColorBrush s_disabledBrush = new(Windows.UI.Color.FromArgb(255, 158, 158, 158));

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is bool isEnabled && isEnabled)
        {
            return s_enabledBrush;
        }

        return s_disabledBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotSupportedException();
    }
}

/// <summary>
/// bool (IsPrimary) を「プライマリ」/「セカンダリ」テキストに変換する。
/// </summary>
public sealed class BoolToPrimaryTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        return value is bool isPrimary && isPrimary ? "プライマリ" : "セカンダリ";
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotSupportedException();
    }
}

/// <summary>
/// bool を表示/非表示に変換する。
/// </summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        return value is bool boolValue && boolValue ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotSupportedException();
    }
}

/// <summary>
/// ScreensText ("-" か否か) で交差状態のブラシを返す。
/// </summary>
public sealed class ScreensToStatusBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush s_intersectingBrush = new(Windows.UI.Color.FromArgb(255, 255, 152, 0));
    private static readonly SolidColorBrush s_noIntersectionBrush = new(Windows.UI.Color.FromArgb(255, 158, 158, 158));

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is string text && text != "-")
        {
            return s_intersectingBrush;
        }

        return s_noIntersectionBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotSupportedException();
    }
}

/// <summary>
/// GuardLogLevel をレベルごとの色ブラシに変換する。
/// </summary>
public sealed class LogLevelToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush s_traceBrush = new(Windows.UI.Color.FromArgb(255, 117, 117, 117));
    private static readonly SolidColorBrush s_infoBrush = new(Windows.UI.Color.FromArgb(255, 33, 150, 243));
    private static readonly SolidColorBrush s_warningBrush = new(Windows.UI.Color.FromArgb(255, 255, 152, 0));
    private static readonly SolidColorBrush s_errorBrush = new(Windows.UI.Color.FromArgb(255, 244, 67, 54));
    private static readonly SolidColorBrush s_criticalBrush = new(Windows.UI.Color.FromArgb(255, 183, 28, 28));

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is GuardLogLevel level)
        {
            return level switch
            {
                GuardLogLevel.Trace => s_traceBrush,
                GuardLogLevel.Info => s_infoBrush,
                GuardLogLevel.Warning => s_warningBrush,
                GuardLogLevel.Error => s_errorBrush,
                GuardLogLevel.Critical => s_criticalBrush,
                _ => s_traceBrush
            };
        }

        return s_traceBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotSupportedException();
    }
}

using System;
using System.Collections.Generic;
using MonitorPrivacyGuard.Services;

namespace MonitorPrivacyGuard.Models;

public sealed class GuardConfiguration
{
    public bool ProtectionEnabled { get; set; } = true;

    public bool StartWithWindows { get; set; }

    public bool StartMinimized { get; set; }

    public bool RunElevatedForHighIntegrityTargets { get; set; }

    public CloseButtonBehavior CloseButtonBehavior { get; set; } = CloseButtonBehavior.Ask;

    public AppThemeMode ThemeMode { get; set; } = AppThemeMode.System;

    public string UiLanguageTag { get; set; } = "ja-JP";

    public int TrackingIntervalMs { get; set; } = 250;

    public List<AppRule> Rules { get; set; } = [];
}

public sealed class AppRule
{
    public string RuleId { get; set; } = Guid.NewGuid().ToString("N");

    public string DisplayName { get; set; } = string.Empty;

    public string ExecutablePath { get; set; } = string.Empty;

    public ListMode ListMode { get; set; } = ListMode.Blacklist;

    public List<string> TargetMonitors { get; set; } = [];

    public EffectType EffectType { get; set; } = EffectType.SolidFill;

    public EffectParameters EffectParameters { get; set; } = new();

    public bool Enabled { get; set; } = true;

    public string RuleSummary
    {
        get
        {
            string mode = ListMode == ListMode.Blacklist
                ? LocalizedResources.GetString("Rules.ModeBlacklistShort")
                : LocalizedResources.GetString("Rules.ModeWhitelistShort");
            string effect = EffectType switch
            {
                EffectType.SolidFill => LocalizedResources.GetString("Rules.EffectTypeSolidFill"),
                EffectType.Blur => LocalizedResources.GetString("Rules.EffectTypeBlur"),
                EffectType.PseudoTransparentExperimental => LocalizedResources.GetString("Rules.EffectTypePseudoTransparent"),
                _ => EffectType.ToString()
            };

            return LocalizedResources.Format("Rules.RuleSummaryFormat", mode, TargetMonitors.Count, effect);
        }
    }
}

public sealed class EffectParameters
{
    public string SolidColor { get; set; } = "#101010";

    public byte Opacity { get; set; } = 230;

    public int BlurRadius { get; set; } = 24;
}

public sealed record MonitorDescriptor(
    string MonitorId,
    string DeviceName,
    NativeRect Bounds,
    NativeRect WorkArea,
    bool IsPrimary,
    int TopologyGeneration)
{
    public string DisplayText => $"{DeviceName} {Bounds.Width}x{Bounds.Height} @ {Bounds.Left},{Bounds.Top}";
}

public sealed record RunningWindowInfo(
    IntPtr Hwnd,
    int ProcessId,
    string ExecutablePath,
    string DisplayName,
    string WindowTitle,
    NativeRect Bounds)
{
    public string DisplayText => $"{DisplayName} - {WindowTitle} ({ProcessId})";
}

public sealed record ProtectedWindowStatus(
    string RuleId,
    int ProcessId,
    IntPtr Hwnd,
    string WindowTitle,
    NativeRect CurrentBounds,
    IReadOnlyList<string> IntersectingMonitors,
    EffectType EffectType,
    DateTimeOffset UpdatedAt)
{
    public string HwndText => $"0x{Hwnd.ToInt64():X}";

    public string BoundsText => $"{CurrentBounds.Left},{CurrentBounds.Top} {CurrentBounds.Width}x{CurrentBounds.Height}";

    public string MonitorsText => IntersectingMonitors.Count == 0 ? "-" : string.Join(", ", IntersectingMonitors);
}

public sealed record GuardLogEntry(
    DateTimeOffset Timestamp,
    string Module,
    GuardLogLevel Level,
    string Message,
    string? RuleId = null,
    IntPtr? Hwnd = null,
    int? ProcessId = null,
    string? MonitorId = null)
{
    public string TimestampText => Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
}

public sealed record EngineSnapshot(
    int RuleCount,
    int TrackedWindowCount,
    int OverlayCount,
    string? LastError,
    IReadOnlyList<ProtectedWindowStatus> Windows);

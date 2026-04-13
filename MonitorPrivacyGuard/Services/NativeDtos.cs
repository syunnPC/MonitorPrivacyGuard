using System.Collections.Generic;
using MonitorPrivacyGuard.Models;

namespace MonitorPrivacyGuard.Services;

internal sealed class NativeRunningWindowDto
{
    public long Hwnd { get; set; }

    public int ProcessId { get; set; }

    public string? ExecutablePath { get; set; }

    public string? DisplayName { get; set; }

    public string? WindowTitle { get; set; }

    public NativeRect Bounds { get; set; }
}

internal sealed class NativeMonitorDto
{
    public string? MonitorId { get; set; }

    public string? DeviceName { get; set; }

    public string? WindowsDisplayNumber { get; set; }

    public string? RawDeviceName { get; set; }

    public string? DeviceInterfaceName { get; set; }

    public string? DeviceInstanceId { get; set; }

    public string? EdidSerial { get; set; }

    public List<string> DuplicateTargetIdentifiers { get; set; } = [];

    public NativeRect Bounds { get; set; }

    public NativeRect WorkArea { get; set; }

    public bool IsPrimary { get; set; }

    public bool IsConnected { get; set; } = true;

    public bool IsDuplicateSource { get; set; }

    public int TopologyGeneration { get; set; }
}

internal sealed class NativeSnapshotDto
{
    public int RuleCount { get; set; }

    public int TrackedWindowCount { get; set; }

    public int OverlayCount { get; set; }

    public string? LastError { get; set; }

    public List<NativeProtectedWindowStatusDto> Windows { get; set; } = [];
}

internal sealed class NativeProtectedWindowStatusDto
{
    public string? RuleId { get; set; }

    public int ProcessId { get; set; }

    public long Hwnd { get; set; }

    public string? WindowTitle { get; set; }

    public NativeRect CurrentBounds { get; set; }

    public List<string> IntersectingMonitors { get; set; } = [];

    public int EffectType { get; set; }
}

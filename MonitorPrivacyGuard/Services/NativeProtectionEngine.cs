using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using MonitorPrivacyGuard.Models;
using MonitorPrivacyGuard.Serialization;

namespace MonitorPrivacyGuard.Services;

public sealed class NativeProtectionEngine : IDisposable
{
    private const int TrackingIntervalMinMs = 10;
    private const int TrackingIntervalMaxMs = 2000;

    private readonly GuardLogService _log;
    private readonly object _configurationSyncRoot = new();
    private readonly Timer _snapshotTimer;
    private readonly NativeLogCallback _logCallback;
    private readonly NativeIntegrityFilter _integrityFilter;
    private string? _appliedConfigurationSignature;
    private bool _isDisposed;

    public NativeProtectionEngine(GuardLogService log, NativeIntegrityFilter integrityFilter = NativeIntegrityFilter.All)
    {
        _log = log;
        _integrityFilter = integrityFilter;
        _logCallback = OnNativeLog;
        NativeMethods.MpgSetLogCallback(_logCallback);
        _snapshotTimer = new Timer(_ => PublishSnapshot(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public event EventHandler<EngineSnapshot>? SnapshotUpdated;

    public Func<EngineSnapshot?>? AdditionalSnapshotProvider { get; set; }

    public void Start(GuardConfiguration configuration)
    {
        ThrowIfDisposed();
        CheckResult(NativeMethods.MpgStart(), "Core の開始に失敗しました");
        try
        {
            UpdateConfiguration(configuration);
            _snapshotTimer.Change(TimeSpan.Zero, TimeSpan.FromSeconds(1));
        }
        catch
        {
            NativeMethods.MpgStop();
            throw;
        }
    }

    public void UpdateConfiguration(GuardConfiguration configuration)
    {
        ThrowIfDisposed();
        string configurationSignature = CreateConfigurationSignature(configuration);
        lock (_configurationSyncRoot)
        {
            if (string.Equals(_appliedConfigurationSignature, configurationSignature, StringComparison.Ordinal))
            {
                return;
            }

            CheckResult(NativeMethods.MpgSetProtectionEnabled(configuration.ProtectionEnabled ? 1 : 0), "保護状態の更新に失敗しました");
            int trackingIntervalMs = Math.Clamp(configuration.TrackingIntervalMs, TrackingIntervalMinMs, TrackingIntervalMaxMs);
            CheckResult(NativeMethods.MpgSetEvaluationInterval(trackingIntervalMs), "追従更新間隔の更新に失敗しました");
            CheckResult(NativeMethods.MpgSetIntegrityFilter((int)_integrityFilter), "整合性フィルターの更新に失敗しました");
            CheckResult(NativeMethods.MpgClearRules(), "Core ルールのクリアに失敗しました");

            foreach (AppRule rule in configuration.Rules)
            {
                string targetMonitors = string.Join(
                    '|',
                    rule.TargetMonitors
                        .Where(monitorId => !string.IsNullOrWhiteSpace(monitorId))
                        .Select(monitorId => monitorId.Trim())
                        .Distinct(StringComparer.OrdinalIgnoreCase));
                CheckResult(
                    NativeMethods.MpgAddRule(
                        rule.RuleId,
                        rule.DisplayName,
                        rule.ExecutablePath,
                        (int)rule.ListMode,
                        targetMonitors,
                        (int)rule.EffectType,
                        rule.EffectParameters.SolidColor,
                        rule.EffectParameters.Opacity,
                        rule.EffectParameters.BlurRadius,
                        rule.Enabled ? 1 : 0,
                        rule.ActivationCondition.Enabled ? 1 : 0,
                        rule.ActivationCondition.MinMonitorCount,
                        rule.ActivationCondition.MaxMonitorCount,
                        rule.ActivationCondition.RequireDuplicateDisplay ? 1 : 0,
                        rule.ActivationCondition.RequireTargetMonitorDuplicated ? 1 : 0,
                        rule.ActivationCondition.UseTimeRange ? 1 : 0,
                        rule.ActivationCondition.StartMinuteOfDay,
                        rule.ActivationCondition.EndMinuteOfDay,
                        rule.DeactivationCondition.Enabled ? 1 : 0,
                        rule.DeactivationCondition.MinMonitorCount,
                        rule.DeactivationCondition.MaxMonitorCount,
                        rule.DeactivationCondition.RequireDuplicateDisplay ? 1 : 0,
                        rule.DeactivationCondition.RequireTargetMonitorDuplicated ? 1 : 0,
                        rule.DeactivationCondition.UseTimeRange ? 1 : 0,
                        rule.DeactivationCondition.StartMinuteOfDay,
                        rule.DeactivationCondition.EndMinuteOfDay),
                    $"Core ルールの追加に失敗しました: {rule.DisplayName}");
            }

            _appliedConfigurationSignature = configurationSignature;
        }

        RequestEvaluation();
    }

    public void RequestEvaluation()
    {
        ThrowIfDisposed();
        CheckResult(NativeMethods.MpgRequestEvaluation(), "Core 評価要求に失敗しました");
        PublishSnapshot();
    }

    public IReadOnlyList<RunningWindowInfo> GetRunningWindows()
    {
        ThrowIfDisposed();
        string json = ReadNativeString(NativeMethods.MpgGetRunningWindowsJson);
        List<NativeRunningWindowDto>? windows = DeserializeNativeJson(
            json,
            NativeJsonContext.Default.ListNativeRunningWindowDto,
            "実行中ウィンドウ");
        return windows?
            .Select(window => new RunningWindowInfo(
                new IntPtr(window.Hwnd),
                window.ProcessId,
                window.ExecutablePath ?? string.Empty,
                window.DisplayName ?? string.Empty,
                window.WindowTitle ?? string.Empty,
                window.Bounds))
            .ToList() ?? [];
    }

    public IReadOnlyList<MonitorDescriptor> GetMonitors()
    {
        ThrowIfDisposed();
        string json = ReadNativeString(NativeMethods.MpgGetMonitorsJson);
        List<NativeMonitorDto>? nativeMonitors = DeserializeNativeJson(
            json,
            NativeJsonContext.Default.ListNativeMonitorDto,
            "モニター一覧");
        List<MonitorDescriptor> monitors = nativeMonitors?
            .Select(monitor => new MonitorDescriptor(
                monitor.MonitorId ?? string.Empty,
                monitor.DeviceName ?? string.Empty,
                monitor.DeviceName ?? string.Empty,
                monitor.WindowsDisplayNumber ?? string.Empty,
                monitor.RawDeviceName ?? string.Empty,
                monitor.DeviceInterfaceName ?? string.Empty,
                monitor.DeviceInstanceId ?? string.Empty,
                monitor.EdidSerial ?? string.Empty,
                monitor.DuplicateTargetIdentifiers,
                monitor.Bounds,
                monitor.WorkArea,
                monitor.IsPrimary,
                monitor.IsConnected,
                monitor.IsDuplicateSource,
                monitor.TopologyGeneration))
            .ToList() ?? [];

        return NormalizePrimaryMonitors(monitors);
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _snapshotTimer.Dispose();
        NativeMethods.MpgSetLogCallback(null);
        NativeMethods.MpgStop();
    }

    private void PublishSnapshot()
    {
        if (_isDisposed)
        {
            return;
        }

        try
        {
            string json = ReadNativeString(NativeMethods.MpgGetSnapshotJson);
            NativeSnapshotDto? snapshot = DeserializeNativeJson(
                json,
                NativeJsonContext.Default.NativeSnapshotDto,
                "スナップショット");
            if (snapshot is null)
            {
                return;
            }

            EngineSnapshot managedSnapshot = new(
                snapshot.RuleCount,
                snapshot.TrackedWindowCount,
                snapshot.OverlayCount,
                string.IsNullOrWhiteSpace(snapshot.LastError) ? null : snapshot.LastError,
                [.. snapshot.Windows.Select(window => new ProtectedWindowStatus(
                    window.RuleId ?? string.Empty,
                    window.ProcessId,
                    new IntPtr(window.Hwnd),
                    window.WindowTitle ?? string.Empty,
                    window.CurrentBounds,
                    window.IntersectingMonitors,
                    ToManagedEffectType(window.EffectType),
                    DateTimeOffset.Now))]);

            EngineSnapshot? additionalSnapshot = AdditionalSnapshotProvider?.Invoke();
            if (additionalSnapshot is not null)
            {
                managedSnapshot = MergeSnapshots(managedSnapshot, additionalSnapshot);
            }

            SnapshotUpdated?.Invoke(this, managedSnapshot);
        }
        catch (Exception exception)
        {
            _log.Error("NativeCore", "Core スナップショットの取得に失敗しました", exception);
        }
    }

    private void OnNativeLog(int level, string module, string message, string ruleId, long hwnd, int processId, string monitorId)
    {
        _log.Write(
            module,
            (GuardLogLevel)Math.Clamp(level, 0, (int)GuardLogLevel.Critical),
            message,
            string.IsNullOrWhiteSpace(ruleId) ? null : ruleId,
            hwnd == 0 ? null : new IntPtr(hwnd),
            processId == 0 ? null : processId,
            string.IsNullOrWhiteSpace(monitorId) ? null : monitorId);
    }

    private static string ReadNativeString(Func<IntPtr> nativeCall)
    {
        IntPtr pointer = nativeCall();
        if (pointer == IntPtr.Zero)
        {
            return string.Empty;
        }

        try
        {
            return Marshal.PtrToStringUni(pointer) ?? string.Empty;
        }
        finally
        {
            NativeMethods.MpgFreeString(pointer);
        }
    }

    private static IReadOnlyList<MonitorDescriptor> NormalizePrimaryMonitors(List<MonitorDescriptor> monitors)
    {
        bool primaryFound = false;
        for (int index = 0; index < monitors.Count; index++)
        {
            MonitorDescriptor monitor = monitors[index];
            if (!monitor.IsPrimary)
            {
                continue;
            }

            if (!primaryFound)
            {
                primaryFound = true;
                continue;
            }

            monitors[index] = monitor with { IsPrimary = false };
        }

        return monitors;
    }

    private static T? DeserializeNativeJson<T>(
        string json,
        JsonTypeInfo<T> typeInfo,
        string payloadName)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return default;
        }

        try
        {
            return JsonSerializer.Deserialize(json, typeInfo);
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException($"Core から取得した {payloadName} JSON の解析に失敗しました。", exception);
        }
    }

    private static EffectType ToManagedEffectType(int effectType)
    {
        return effectType switch
        {
            (int)EffectType.SolidFill => EffectType.SolidFill,
            (int)EffectType.Blur => EffectType.Blur,
            (int)EffectType.PseudoTransparentExperimental => EffectType.PseudoTransparentExperimental,
            _ => EffectType.SolidFill
        };
    }

    private static EngineSnapshot MergeSnapshots(EngineSnapshot primary, EngineSnapshot additional)
    {
        List<ProtectedWindowStatus> windows = [.. primary.Windows, .. additional.Windows];

        string? lastError = CombineLastErrors(primary.LastError, additional.LastError);
        return new EngineSnapshot(
            Math.Max(primary.RuleCount, additional.RuleCount),
            primary.TrackedWindowCount + additional.TrackedWindowCount,
            primary.OverlayCount + additional.OverlayCount,
            lastError,
            windows);
    }

    private static string? CombineLastErrors(string? primary, string? additional)
    {
        if (string.IsNullOrWhiteSpace(primary))
        {
            return string.IsNullOrWhiteSpace(additional) ? null : additional;
        }

        if (string.IsNullOrWhiteSpace(additional))
        {
            return primary;
        }

        return $"{primary}{Environment.NewLine}{additional}";
    }

    private static void CheckResult(int result, string message)
    {
        if (result != 0)
        {
            throw new InvalidOperationException($"{message} (0x{result:X})");
        }
    }

    private string CreateConfigurationSignature(GuardConfiguration configuration)
    {
        string json = JsonSerializer.Serialize(configuration, ConfigJsonContext.Default.GuardConfiguration);
        return $"{(int)_integrityFilter}:{json}";
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    private delegate void NativeLogCallback(
        int level,
        string module,
        string message,
        string ruleId,
        long hwnd,
        int processId,
        string monitorId);

    private static partial class NativeMethods
    {
        [DllImport("MonitorPrivacyGuard.Core.dll", CallingConvention = CallingConvention.StdCall)]
        internal static extern int MpgStart();

        [DllImport("MonitorPrivacyGuard.Core.dll", CallingConvention = CallingConvention.StdCall)]
        internal static extern int MpgStop();

        [DllImport("MonitorPrivacyGuard.Core.dll", CallingConvention = CallingConvention.StdCall)]
        internal static extern int MpgSetLogCallback(NativeLogCallback? callback);

        [DllImport("MonitorPrivacyGuard.Core.dll", CallingConvention = CallingConvention.StdCall)]
        internal static extern int MpgSetProtectionEnabled(int isEnabled);

        [DllImport("MonitorPrivacyGuard.Core.dll", CallingConvention = CallingConvention.StdCall)]
        internal static extern int MpgSetEvaluationInterval(int intervalMs);

        [DllImport("MonitorPrivacyGuard.Core.dll", CallingConvention = CallingConvention.StdCall)]
        internal static extern int MpgSetIntegrityFilter(int filter);

        [DllImport("MonitorPrivacyGuard.Core.dll", CallingConvention = CallingConvention.StdCall)]
        internal static extern int MpgClearRules();

        [DllImport("MonitorPrivacyGuard.Core.dll", CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Unicode)]
        internal static extern int MpgAddRule(
            string ruleId,
            string displayName,
            string executablePath,
            int listMode,
            string targetMonitors,
            int effectType,
            string solidColor,
            int opacity,
            int blurRadius,
            int isEnabled,
            int activationConditionEnabled,
            int activationMinMonitorCount,
            int activationMaxMonitorCount,
            int activationRequireDuplicateDisplay,
            int activationRequireTargetMonitorDuplicated,
            int activationUseTimeRange,
            int activationStartMinuteOfDay,
            int activationEndMinuteOfDay,
            int deactivationConditionEnabled,
            int deactivationMinMonitorCount,
            int deactivationMaxMonitorCount,
            int deactivationRequireDuplicateDisplay,
            int deactivationRequireTargetMonitorDuplicated,
            int deactivationUseTimeRange,
            int deactivationStartMinuteOfDay,
            int deactivationEndMinuteOfDay);

        [DllImport("MonitorPrivacyGuard.Core.dll", CallingConvention = CallingConvention.StdCall)]
        internal static extern int MpgRequestEvaluation();

        [DllImport("MonitorPrivacyGuard.Core.dll", CallingConvention = CallingConvention.StdCall)]
        internal static extern IntPtr MpgGetRunningWindowsJson();

        [DllImport("MonitorPrivacyGuard.Core.dll", CallingConvention = CallingConvention.StdCall)]
        internal static extern IntPtr MpgGetMonitorsJson();

        [DllImport("MonitorPrivacyGuard.Core.dll", CallingConvention = CallingConvention.StdCall)]
        internal static extern IntPtr MpgGetSnapshotJson();

        [DllImport("MonitorPrivacyGuard.Core.dll", CallingConvention = CallingConvention.StdCall)]
        internal static extern void MpgFreeString(IntPtr value);
    }
}

public enum NativeIntegrityFilter
{
    All = 0,
    MediumOrLower = 1,
    HighOrHigher = 2
}

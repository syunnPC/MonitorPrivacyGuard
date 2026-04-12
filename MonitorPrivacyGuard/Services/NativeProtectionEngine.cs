using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using MonitorPrivacyGuard.Models;
using MonitorPrivacyGuard.Serialization;

namespace MonitorPrivacyGuard.Services;

public sealed class NativeProtectionEngine : IDisposable
{
    private readonly GuardLogService _log;
    private readonly Timer _snapshotTimer;
    private readonly NativeLogCallback _logCallback;
    private readonly NativeIntegrityFilter _integrityFilter;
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

    public void Start(GuardConfiguration configuration)
    {
        ThrowIfDisposed();
        CheckResult(NativeMethods.MpgStart(), "Core の開始に失敗しました");
        UpdateConfiguration(configuration);
        _snapshotTimer.Change(TimeSpan.Zero, TimeSpan.FromSeconds(1));
    }

    public void UpdateConfiguration(GuardConfiguration configuration)
    {
        ThrowIfDisposed();
        CheckResult(NativeMethods.MpgSetProtectionEnabled(configuration.ProtectionEnabled ? 1 : 0), "保護状態の更新に失敗しました");
        int trackingIntervalMs = Math.Clamp(configuration.TrackingIntervalMs, 80, 2000);
        CheckResult(NativeMethods.MpgSetEvaluationInterval(trackingIntervalMs), "追従更新間隔の更新に失敗しました");
        CheckResult(NativeMethods.MpgSetIntegrityFilter((int)_integrityFilter), "整合性フィルターの更新に失敗しました");
        CheckResult(NativeMethods.MpgClearRules(), "Core ルールのクリアに失敗しました");

        foreach (AppRule rule in configuration.Rules)
        {
            string targetScreens = string.Join('|', rule.TargetScreens);
            CheckResult(
                NativeMethods.MpgAddRule(
                    rule.RuleId,
                    rule.DisplayName,
                    rule.ExecutablePath,
                    (int)rule.ListMode,
                    targetScreens,
                    (int)rule.EffectType,
                    rule.EffectParameters.SolidColor,
                    rule.EffectParameters.Opacity,
                    rule.EffectParameters.BlurRadius,
                    rule.Enabled ? 1 : 0),
                $"Core ルールの追加に失敗しました: {rule.DisplayName}");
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
        return JsonSerializer.Deserialize(json, NativeJsonContext.Default.ListNativeRunningWindowDto)?
            .Select(window => new RunningWindowInfo(
                new IntPtr(window.Hwnd),
                window.ProcessId,
                window.ExecutablePath ?? string.Empty,
                window.DisplayName ?? string.Empty,
                window.WindowTitle ?? string.Empty,
                window.Bounds))
            .ToList() ?? [];
    }

    public IReadOnlyList<ScreenDescriptor> GetScreens()
    {
        ThrowIfDisposed();
        string json = ReadNativeString(NativeMethods.MpgGetScreensJson);
        List<ScreenDescriptor> screens = JsonSerializer.Deserialize(json, NativeJsonContext.Default.ListNativeScreenDto)?
            .Select(screen => new ScreenDescriptor(
                screen.ScreenId ?? string.Empty,
                screen.DeviceName ?? string.Empty,
                screen.Bounds,
                screen.WorkArea,
                screen.IsPrimary,
                screen.TopologyGeneration))
            .ToList() ?? [];

        return NormalizePrimaryScreens(screens);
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
            NativeSnapshotDto? snapshot = JsonSerializer.Deserialize(json, NativeJsonContext.Default.NativeSnapshotDto);
            if (snapshot is null)
            {
                return;
            }

            EngineSnapshot managedSnapshot = new(
                snapshot.RuleCount,
                snapshot.TrackedWindowCount,
                snapshot.OverlayCount,
                string.IsNullOrWhiteSpace(snapshot.LastError) ? null : snapshot.LastError,
                snapshot.Windows.Select(window => new ProtectedWindowStatus(
                    window.RuleId ?? string.Empty,
                    window.ProcessId,
                    new IntPtr(window.Hwnd),
                    window.WindowTitle ?? string.Empty,
                    window.CurrentBounds,
                    window.IntersectingScreens,
                    (EffectType)window.EffectType,
                    DateTimeOffset.Now)).ToList());

            SnapshotUpdated?.Invoke(this, managedSnapshot);
        }
        catch (Exception exception)
        {
            _log.Error("NativeCore", "Core スナップショットの取得に失敗しました", exception);
        }
    }

    private void OnNativeLog(int level, string module, string message, string ruleId, long hwnd, int processId, string screenId)
    {
        _log.Write(
            module,
            (GuardLogLevel)Math.Clamp(level, 0, (int)GuardLogLevel.Critical),
            message,
            string.IsNullOrWhiteSpace(ruleId) ? null : ruleId,
            hwnd == 0 ? null : new IntPtr(hwnd),
            processId == 0 ? null : processId,
            string.IsNullOrWhiteSpace(screenId) ? null : screenId);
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

    private static IReadOnlyList<ScreenDescriptor> NormalizePrimaryScreens(List<ScreenDescriptor> screens)
    {
        bool primaryFound = false;
        for (int index = 0; index < screens.Count; index++)
        {
            ScreenDescriptor screen = screens[index];
            if (!screen.IsPrimary)
            {
                continue;
            }

            if (!primaryFound)
            {
                primaryFound = true;
                continue;
            }

            screens[index] = screen with { IsPrimary = false };
        }

        return screens;
    }

    private static void CheckResult(int result, string message)
    {
        if (result != 0)
        {
            throw new InvalidOperationException($"{message} (0x{result:X})");
        }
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
        string screenId);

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
            string targetScreens,
            int effectType,
            string solidColor,
            int opacity,
            int blurRadius,
            int isEnabled);

        [DllImport("MonitorPrivacyGuard.Core.dll", CallingConvention = CallingConvention.StdCall)]
        internal static extern int MpgRequestEvaluation();

        [DllImport("MonitorPrivacyGuard.Core.dll", CallingConvention = CallingConvention.StdCall)]
        internal static extern IntPtr MpgGetRunningWindowsJson();

        [DllImport("MonitorPrivacyGuard.Core.dll", CallingConvention = CallingConvention.StdCall)]
        internal static extern IntPtr MpgGetScreensJson();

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

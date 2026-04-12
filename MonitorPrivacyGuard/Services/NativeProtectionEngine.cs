using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using MonitorPrivacyGuard.Models;

namespace MonitorPrivacyGuard.Services;

public sealed class NativeProtectionEngine : IDisposable
{
    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly GuardLogService _log;
    private readonly Timer _snapshotTimer;
    private readonly NativeLogCallback _logCallback;
    private bool _isDisposed;

    public NativeProtectionEngine(GuardLogService log)
    {
        _log = log;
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
        return JsonSerializer.Deserialize<List<NativeRunningWindowDto>>(json, s_jsonOptions)?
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
        return JsonSerializer.Deserialize<List<NativeScreenDto>>(json, s_jsonOptions)?
            .Select(screen => new ScreenDescriptor(
                screen.ScreenId ?? string.Empty,
                screen.DeviceName ?? string.Empty,
                screen.Bounds,
                screen.WorkArea,
                screen.IsPrimary,
                screen.TopologyGeneration))
            .ToList() ?? [];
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
            NativeSnapshotDto? snapshot = JsonSerializer.Deserialize<NativeSnapshotDto>(json, s_jsonOptions);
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

    private sealed class NativeRunningWindowDto
    {
        public long Hwnd { get; set; }

        public int ProcessId { get; set; }

        public string? ExecutablePath { get; set; }

        public string? DisplayName { get; set; }

        public string? WindowTitle { get; set; }

        public NativeRect Bounds { get; set; }
    }

    private sealed class NativeScreenDto
    {
        public string? ScreenId { get; set; }

        public string? DeviceName { get; set; }

        public NativeRect Bounds { get; set; }

        public NativeRect WorkArea { get; set; }

        public bool IsPrimary { get; set; }

        public int TopologyGeneration { get; set; }
    }

    private sealed class NativeSnapshotDto
    {
        public int RuleCount { get; set; }

        public int TrackedWindowCount { get; set; }

        public int OverlayCount { get; set; }

        public string? LastError { get; set; }

        public List<NativeProtectedWindowStatusDto> Windows { get; set; } = [];
    }

    private sealed class NativeProtectedWindowStatusDto
    {
        public string? RuleId { get; set; }

        public int ProcessId { get; set; }

        public long Hwnd { get; set; }

        public string? WindowTitle { get; set; }

        public NativeRect CurrentBounds { get; set; }

        public List<string> IntersectingScreens { get; set; } = [];

        public int EffectType { get; set; }
    }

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

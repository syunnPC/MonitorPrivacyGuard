using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using MonitorPrivacyGuard.Models;

namespace MonitorPrivacyGuard.Services;

public sealed class ElevatedOverlayHelperHost : IDisposable
{
    public const string HelperArgument = "--elevated-overlay-helper";
    public const string ParentProcessArgumentPrefix = "--parent-pid=";
    public const string ShutdownEventArgumentPrefix = "--shutdown-event=";
    public const string ShutdownEventNamePrefix = @"Local\MonitorPrivacyGuard.ElevatedOverlayHelper.";

    private readonly GuardLogService _log = new();
    private readonly ConfigurationStore _configurationStore;
    private readonly NativeProtectionEngine _engine;
    private readonly ElevatedOverlaySnapshotStore _snapshotStore;
    private readonly Timer _configurationTimer;
    private readonly Timer _parentTimer;
    private readonly DispatcherQueue _dispatcherQueue;
    private readonly int _parentProcessId;
    private readonly string _shutdownEventName;
    private EventWaitHandle? _shutdownEvent;
    private RegisteredWaitHandle? _shutdownWaitHandle;
    private DateTimeOffset? _configurationLastWriteTimeUtc;
    private int _isExitRequested;
    private int _isReloadingConfiguration;
    private bool _isDisposed;

    public ElevatedOverlayHelperHost(int parentProcessId, string shutdownEventName)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(parentProcessId, 0);
        if (!IsValidShutdownEventName(shutdownEventName, parentProcessId))
        {
            throw new ArgumentException("Invalid shutdown event name.", nameof(shutdownEventName));
        }

        _parentProcessId = parentProcessId;
        _shutdownEventName = shutdownEventName;
        _configurationStore = new ConfigurationStore(_log);
        _engine = new NativeProtectionEngine(_log, NativeIntegrityFilter.HighOrHigher);
        _snapshotStore = new ElevatedOverlaySnapshotStore(_log);
        _configurationTimer = new Timer(_ => ReloadConfiguration(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _parentTimer = new Timer(_ => ExitIfParentClosed(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();
    }

    public static bool TryParseLaunchArguments(string launchArguments, out int parentProcessId, out string shutdownEventName)
    {
        if (TryParseArguments(Environment.GetCommandLineArgs().Skip(1), out parentProcessId, out shutdownEventName))
        {
            return true;
        }

        return TryParseArguments(
            launchArguments.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            out parentProcessId,
            out shutdownEventName);
    }

    private static bool TryParseArguments(IEnumerable<string> arguments, out int parentProcessId, out string shutdownEventName)
    {
        parentProcessId = 0;
        shutdownEventName = string.Empty;
        bool isHelper = false;

        foreach (string argument in arguments)
        {
            if (string.Equals(argument, HelperArgument, StringComparison.OrdinalIgnoreCase))
            {
                isHelper = true;
                continue;
            }

            if (argument.StartsWith(ParentProcessArgumentPrefix, StringComparison.OrdinalIgnoreCase))
            {
                _ = int.TryParse(argument[ParentProcessArgumentPrefix.Length..], out parentProcessId);
                continue;
            }

            if (argument.StartsWith(ShutdownEventArgumentPrefix, StringComparison.OrdinalIgnoreCase))
            {
                shutdownEventName = argument[ShutdownEventArgumentPrefix.Length..];
            }
        }

        return isHelper &&
            parentProcessId > 0 &&
            IsValidShutdownEventName(shutdownEventName, parentProcessId);
    }

    public void Start()
    {
        bool loadedConfiguration = _configurationStore.TryLoad(out GuardConfiguration configuration);
        _configurationLastWriteTimeUtc = loadedConfiguration
            ? _configurationStore.GetSettingsLastWriteTimeUtc()
            : null;
        _engine.SnapshotUpdated += EngineSnapshotUpdated;
        _engine.Start(configuration);
        StartShutdownEventWatcher();
        _configurationTimer.Change(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
        _parentTimer.Change(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3));
        _log.Info("ElevatedHelper", "高整合性プロセス用オーバーレイヘルパーを開始しました");
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _shutdownWaitHandle?.Unregister(null);
        _shutdownWaitHandle = null;
        _shutdownEvent?.Dispose();
        _shutdownEvent = null;
        _configurationTimer.Dispose();
        _parentTimer.Dispose();
        _engine.SnapshotUpdated -= EngineSnapshotUpdated;
        _engine.Dispose();
        _snapshotStore.Delete(_parentProcessId);
        _log.Info("ElevatedHelper", "高整合性プロセス用オーバーレイヘルパーを停止しました");
    }

    private void EngineSnapshotUpdated(object? sender, EngineSnapshot snapshot)
    {
        _snapshotStore.Save(_parentProcessId, snapshot);
    }

    private void ReloadConfiguration()
    {
        if (_isDisposed || Interlocked.Exchange(ref _isReloadingConfiguration, 1) != 0)
        {
            return;
        }

        try
        {
            DateTimeOffset? currentLastWriteTimeUtc = _configurationStore.GetSettingsLastWriteTimeUtc();
            if (Nullable.Equals(_configurationLastWriteTimeUtc, currentLastWriteTimeUtc))
            {
                return;
            }

            if (!_configurationStore.TryLoad(out GuardConfiguration configuration))
            {
                return;
            }

            _configurationLastWriteTimeUtc = currentLastWriteTimeUtc;
            _engine.UpdateConfiguration(configuration);
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or ObjectDisposedException)
        {
            _log.Error("ElevatedHelper", "高整合性プロセス用ヘルパーの設定更新に失敗しました", exception);
        }
        finally
        {
            Interlocked.Exchange(ref _isReloadingConfiguration, 0);
        }
    }

    private void ExitIfParentClosed()
    {
        if (_isDisposed || _parentProcessId <= 0)
        {
            return;
        }

        try
        {
            using Process parentProcess = Process.GetProcessById(_parentProcessId);
            if (!parentProcess.HasExited)
            {
                return;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // 親プロセスが見つからない場合も終了対象として扱う。
        }

        RequestExit();
    }

    private void StartShutdownEventWatcher()
    {
        try
        {
            _shutdownEvent = EventWaitHandle.OpenExisting(_shutdownEventName);
            _shutdownWaitHandle = ThreadPool.RegisterWaitForSingleObject(
                _shutdownEvent,
                (_, _) => RequestExit(),
                null,
                Timeout.InfiniteTimeSpan,
                executeOnlyOnce: true);
        }
        catch (Exception exception) when (
            exception is WaitHandleCannotBeOpenedException or
            UnauthorizedAccessException or
            IOException)
        {
            _log.Warning("ElevatedHelper", $"終了要求イベントを監視できませんでした: {exception.Message}");
        }
    }

    private static bool IsValidShutdownEventName(string shutdownEventName, int parentProcessId)
    {
        if (parentProcessId <= 0 ||
            !shutdownEventName.StartsWith(ShutdownEventNamePrefix, StringComparison.Ordinal))
        {
            return false;
        }

        string suffix = shutdownEventName[ShutdownEventNamePrefix.Length..];
        int separatorIndex = suffix.IndexOf('.', StringComparison.Ordinal);
        if (separatorIndex <= 0 || separatorIndex >= suffix.Length - 1)
        {
            return false;
        }

        return int.TryParse(suffix[..separatorIndex], out int eventParentProcessId) &&
            eventParentProcessId == parentProcessId &&
            Guid.TryParseExact(suffix[(separatorIndex + 1)..], "N", out _);
    }

    private void RequestExit()
    {
        if (Interlocked.Exchange(ref _isExitRequested, 1) != 0)
        {
            return;
        }

        bool enqueued = _dispatcherQueue.TryEnqueue(() =>
        {
            Dispose();
            Application.Current.Exit();
        });
        if (!enqueued)
        {
            Dispose();
            Environment.Exit(0);
        }
    }
}


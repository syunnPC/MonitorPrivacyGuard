using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using MonitorPrivacyGuard.Models;

namespace MonitorPrivacyGuard.Services;

public sealed class ElevatedOverlayHelperLauncher : IDisposable
{
    private static readonly TimeSpan s_helperShutdownTimeout = TimeSpan.FromSeconds(2);

    private readonly GuardLogService _log;
    private Process? _helperProcess;
    private EventWaitHandle? _shutdownEvent;
    private string? _shutdownEventName;
    private bool _isDisposed;

    public ElevatedOverlayHelperLauncher(GuardLogService log)
    {
        _log = log;
    }

    public void ApplyConfiguration(GuardConfiguration configuration)
    {
        if (_isDisposed)
        {
            return;
        }

        bool shouldRun = configuration.RunElevatedForHighIntegrityTargets &&
            configuration.ProtectionEnabled &&
            configuration.Rules.Exists(rule => rule.Enabled);
        if (!shouldRun)
        {
            Stop();
            return;
        }

        if (IsHelperRunning())
        {
            return;
        }

        Start();
    }

    public void Restart(GuardConfiguration configuration)
    {
        Stop();
        ApplyConfiguration(configuration);
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        Stop();
    }

    private void Start()
    {
        string? executablePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            _log.Warning("ElevatedHelper", "実行ファイルのパスを取得できないため、高整合性プロセス用ヘルパーを開始できませんでした");
            return;
        }

        try
        {
            _shutdownEventName = $"{ElevatedOverlayHelperHost.ShutdownEventNamePrefix}{Environment.ProcessId}.{Guid.NewGuid():N}";
            _shutdownEvent = new EventWaitHandle(false, EventResetMode.ManualReset, _shutdownEventName);
            ProcessStartInfo startInfo = new()
            {
                FileName = executablePath,
                Arguments = $"{ElevatedOverlayHelperHost.HelperArgument} {ElevatedOverlayHelperHost.ParentProcessArgumentPrefix}{Environment.ProcessId} {ElevatedOverlayHelperHost.ShutdownEventArgumentPrefix}{_shutdownEventName}",
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = AppContext.BaseDirectory
            };

            _helperProcess = Process.Start(startInfo);
            if (_helperProcess is null)
            {
                _log.Warning("ElevatedHelper", "高整合性プロセス用ヘルパーのプロセスを開始できませんでした");
                DisposeShutdownEvent();
                return;
            }

            _log.Info("ElevatedHelper", "高整合性プロセス用ヘルパーを昇格起動しました");
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            _log.Warning("ElevatedHelper", "高整合性プロセス用ヘルパーの昇格がキャンセルされました");
            DisposeShutdownEvent();
        }
        catch (Exception exception)
        {
            _log.Error("ElevatedHelper", "高整合性プロセス用ヘルパーの昇格起動に失敗しました", exception);
            DisposeShutdownEvent();
        }
    }

    private void Stop()
    {
        Process? process = _helperProcess;
        _helperProcess = null;
        EventWaitHandle? shutdownEvent = _shutdownEvent;
        _shutdownEvent = null;
        _shutdownEventName = null;

        if (process is null)
        {
            shutdownEvent?.Dispose();
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                if (shutdownEvent is not null)
                {
                    shutdownEvent.Set();
                    _log.Info("ElevatedHelper", "高整合性プロセス用ヘルパーへ終了要求を送信しました");
                    if (!process.WaitForExit((int)s_helperShutdownTimeout.TotalMilliseconds))
                    {
                        _log.Warning("ElevatedHelper", "高整合性プロセス用ヘルパーの終了確認がタイムアウトしました");
                    }
                }
            }
        }
        catch (Exception exception)
        {
            _log.Warning("ElevatedHelper", $"高整合性プロセス用ヘルパーへの終了要求に失敗しました: {exception.Message}");
        }
        finally
        {
            shutdownEvent?.Dispose();
            process.Dispose();
        }
    }

    private void DisposeShutdownEvent()
    {
        _shutdownEvent?.Dispose();
        _shutdownEvent = null;
        _shutdownEventName = null;
    }

    private bool IsHelperRunning()
    {
        try
        {
            return _helperProcess is { HasExited: false };
        }
        catch (InvalidOperationException)
        {
            _helperProcess = null;
            return false;
        }
    }
}

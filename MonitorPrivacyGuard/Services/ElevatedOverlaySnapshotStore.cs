using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using MonitorPrivacyGuard.Models;
using MonitorPrivacyGuard.Serialization;

namespace MonitorPrivacyGuard.Services;

internal sealed class ElevatedOverlaySnapshotStore
{
    private static readonly Mutex s_snapshotFileMutex = new(false, @"Local\MonitorPrivacyGuard.ElevatedOverlaySnapshotStore");
    private static readonly TimeSpan s_lockTimeout = TimeSpan.FromSeconds(2);

    private readonly GuardLogService _log;
    private readonly string _snapshotDirectory;

    public ElevatedOverlaySnapshotStore(GuardLogService log)
    {
        _log = log;
        _snapshotDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MonitorPrivacyGuard");

        Directory.CreateDirectory(_snapshotDirectory);
    }

    public void Save(int parentProcessId, EngineSnapshot snapshot)
    {
        try
        {
            RunWithSnapshotLock(() => SaveCore(parentProcessId, snapshot));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _log.Warning("ElevatedHelper", $"高整合性プロセス用ヘルパーの実行状態保存に失敗しました: {exception.Message}");
        }
    }

    public EngineSnapshot? Load(int parentProcessId, TimeSpan maxAge)
    {
        try
        {
            return RunWithSnapshotLock(() => LoadCore(parentProcessId, maxAge));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _log.Warning("ElevatedHelper", $"高整合性プロセス用ヘルパーの実行状態読み込みに失敗しました: {exception.Message}");
            return null;
        }
    }

    public void Delete(int parentProcessId)
    {
        try
        {
            RunWithSnapshotLock(() =>
            {
                string snapshotPath = GetSnapshotPath(parentProcessId);
                if (File.Exists(snapshotPath))
                {
                    File.Delete(snapshotPath);
                }
            });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _log.Warning("ElevatedHelper", $"高整合性プロセス用ヘルパーの実行状態削除に失敗しました: {exception.Message}");
        }
    }

    private void SaveCore(int parentProcessId, EngineSnapshot snapshot)
    {
        ElevatedOverlaySnapshotDto dto = ElevatedOverlaySnapshotDto.FromSnapshot(snapshot);
        string json = JsonSerializer.Serialize(dto, ConfigJsonContext.Default.ElevatedOverlaySnapshotDto);
        string snapshotPath = GetSnapshotPath(parentProcessId);
        string temporaryPath = Path.Combine(_snapshotDirectory, $"elevated-helper-snapshot.{parentProcessId}.{Guid.NewGuid():N}.tmp");

        try
        {
            File.WriteAllText(temporaryPath, json);
            if (File.Exists(snapshotPath))
            {
                File.Replace(temporaryPath, snapshotPath, null);
            }
            else
            {
                File.Move(temporaryPath, snapshotPath);
            }
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private EngineSnapshot? LoadCore(int parentProcessId, TimeSpan maxAge)
    {
        string snapshotPath = GetSnapshotPath(parentProcessId);
        if (!File.Exists(snapshotPath))
        {
            return null;
        }

        string json = File.ReadAllText(snapshotPath);
        ElevatedOverlaySnapshotDto? dto = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.ElevatedOverlaySnapshotDto);
        if (dto is null || DateTimeOffset.UtcNow - dto.UpdatedAtUtc > maxAge)
        {
            return null;
        }

        return dto.ToSnapshot();
    }

    private string GetSnapshotPath(int parentProcessId)
    {
        return Path.Combine(_snapshotDirectory, $"elevated-helper-snapshot.{parentProcessId}.json");
    }

    private T RunWithSnapshotLock<T>(Func<T> action)
    {
        bool hasMutex = false;
        try
        {
            hasMutex = s_snapshotFileMutex.WaitOne(s_lockTimeout);
            if (!hasMutex)
            {
                throw new IOException("昇格ヘルパー実行状態ファイルのロック取得がタイムアウトしました。");
            }

            return action();
        }
        catch (AbandonedMutexException)
        {
            hasMutex = true;
            return action();
        }
        finally
        {
            if (hasMutex)
            {
                s_snapshotFileMutex.ReleaseMutex();
            }
        }
    }

    private void RunWithSnapshotLock(Action action)
    {
        RunWithSnapshotLock(() =>
        {
            action();
            return true;
        });
    }
}

internal sealed class ElevatedOverlaySnapshotDto
{
    public DateTimeOffset UpdatedAtUtc { get; set; }

    public int RuleCount { get; set; }

    public int TrackedWindowCount { get; set; }

    public int OverlayCount { get; set; }

    public string? LastError { get; set; }

    public List<ElevatedProtectedWindowStatusDto> Windows { get; set; } = [];

    public static ElevatedOverlaySnapshotDto FromSnapshot(EngineSnapshot snapshot)
    {
        ElevatedOverlaySnapshotDto dto = new()
        {
            UpdatedAtUtc = DateTimeOffset.UtcNow,
            RuleCount = snapshot.RuleCount,
            TrackedWindowCount = snapshot.TrackedWindowCount,
            OverlayCount = snapshot.OverlayCount,
            LastError = snapshot.LastError
        };

        foreach (ProtectedWindowStatus window in snapshot.Windows)
        {
            dto.Windows.Add(new ElevatedProtectedWindowStatusDto
            {
                RuleId = window.RuleId,
                ProcessId = window.ProcessId,
                Hwnd = window.Hwnd.ToInt64(),
                WindowTitle = window.WindowTitle,
                CurrentBounds = window.CurrentBounds,
                IntersectingMonitors = [.. window.IntersectingMonitors],
                EffectType = (int)window.EffectType
            });
        }

        return dto;
    }

    public EngineSnapshot ToSnapshot()
    {
        List<ProtectedWindowStatus> windows = new(Windows.Count);
        foreach (ElevatedProtectedWindowStatusDto window in Windows)
        {
            windows.Add(new ProtectedWindowStatus(
                window.RuleId ?? string.Empty,
                window.ProcessId,
                new IntPtr(window.Hwnd),
                window.WindowTitle ?? string.Empty,
                window.CurrentBounds,
                window.IntersectingMonitors,
                ToEffectType(window.EffectType),
                UpdatedAtUtc));
        }

        return new EngineSnapshot(
            RuleCount,
            TrackedWindowCount,
            OverlayCount,
            string.IsNullOrWhiteSpace(LastError) ? null : LastError,
            windows);
    }

    private static EffectType ToEffectType(int effectType)
    {
        return effectType switch
        {
            (int)EffectType.SolidFill => EffectType.SolidFill,
            (int)EffectType.Blur => EffectType.Blur,
            (int)EffectType.PseudoTransparentExperimental => EffectType.PseudoTransparentExperimental,
            _ => EffectType.SolidFill
        };
    }
}

internal sealed class ElevatedProtectedWindowStatusDto
{
    public string? RuleId { get; set; }

    public int ProcessId { get; set; }

    public long Hwnd { get; set; }

    public string? WindowTitle { get; set; }

    public NativeRect CurrentBounds { get; set; }

    public List<string> IntersectingMonitors { get; set; } = [];

    public int EffectType { get; set; }
}

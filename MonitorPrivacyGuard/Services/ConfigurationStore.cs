using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using MonitorPrivacyGuard.Models;
using MonitorPrivacyGuard.Serialization;

namespace MonitorPrivacyGuard.Services;

public sealed class ConfigurationStore
{
    private static readonly Mutex s_settingsFileMutex = new(false, @"Local\MonitorPrivacyGuard.ConfigurationStore");
    private static readonly TimeSpan s_lockTimeout = TimeSpan.FromSeconds(5);

    private readonly GuardLogService _log;
    private readonly string _settingsPath;
    private readonly string _settingsDirectory;

    public ConfigurationStore(GuardLogService log)
    {
        _log = log;

        _settingsDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MonitorPrivacyGuard");

        Directory.CreateDirectory(_settingsDirectory);
        _settingsPath = Path.Combine(_settingsDirectory, "settings.json");
    }

    public GuardConfiguration Load()
    {
        try
        {
            return RunWithSettingsLock(LoadCore);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _log.Error("Config", "設定ファイルのロック取得または読み込みに失敗したため初期設定で起動します", exception);
            return new GuardConfiguration();
        }
    }

    public void Save(GuardConfiguration configuration)
    {
        try
        {
            RunWithSettingsLock(() => SaveCore(configuration));
            _log.Info("Config", "設定を保存しました");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _log.Error("Config", "設定ファイルの保存に失敗しました", exception);
        }
    }

    private GuardConfiguration LoadCore()
    {
        if (!File.Exists(_settingsPath))
        {
            return new GuardConfiguration();
        }

        try
        {
            string json = File.ReadAllText(_settingsPath);
            return NormalizeConfiguration(JsonSerializer.Deserialize(json, ConfigJsonContext.Default.GuardConfiguration) ?? new GuardConfiguration());
        }
        catch (JsonException exception)
        {
            BackupBrokenSettingsFile();
            _log.Error("Config", "設定ファイルの読み込みに失敗したため初期設定で起動します", exception);
            return new GuardConfiguration();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _log.Error("Config", "設定ファイルにアクセスできないため初期設定で起動します", exception);
            return new GuardConfiguration();
        }
    }

    private void SaveCore(GuardConfiguration configuration)
    {
        NormalizeConfiguration(configuration);
        string json = JsonSerializer.Serialize(configuration, ConfigJsonContext.Default.GuardConfiguration);
        string temporaryPath = Path.Combine(_settingsDirectory, $"settings.{Guid.NewGuid():N}.tmp");

        try
        {
            File.WriteAllText(temporaryPath, json);
            if (File.Exists(_settingsPath))
            {
                File.Replace(temporaryPath, _settingsPath, null);
            }
            else
            {
                File.Move(temporaryPath, _settingsPath);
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

    private void BackupBrokenSettingsFile()
    {
        string backupPath = _settingsPath + ".broken-" + DateTimeOffset.Now.ToString("yyyyMMddHHmmss");
        try
        {
            File.Copy(_settingsPath, backupPath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _log.Warning("Config", $"壊れた設定ファイルのバックアップに失敗しました: {exception.Message}");
        }
    }

    private static GuardConfiguration NormalizeConfiguration(GuardConfiguration configuration)
    {
        configuration.MonitorNames ??= [];
        configuration.Rules ??= [];
        foreach (AppRule rule in configuration.Rules)
        {
            rule.TargetMonitors ??= [];
            rule.EffectParameters ??= new EffectParameters();
            rule.ActivationCondition ??= new RuleCondition();
            rule.DeactivationCondition ??= new RuleCondition();
        }

        configuration.MonitorNames.RemoveAll(mapping => string.IsNullOrWhiteSpace(mapping.MonitorId));
        return configuration;
    }

    private T RunWithSettingsLock<T>(Func<T> action)
    {
        bool hasMutex = false;
        try
        {
            hasMutex = s_settingsFileMutex.WaitOne(s_lockTimeout);
            if (!hasMutex)
            {
                throw new IOException("設定ファイルのロック取得がタイムアウトしました。");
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
                s_settingsFileMutex.ReleaseMutex();
            }
        }
    }

    private void RunWithSettingsLock(Action action)
    {
        RunWithSettingsLock(() =>
        {
            action();
            return true;
        });
    }
}

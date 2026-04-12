using System;
using System.IO;
using System.Text.Json;
using MonitorPrivacyGuard.Models;
using MonitorPrivacyGuard.Serialization;

namespace MonitorPrivacyGuard.Services;

public sealed class ConfigurationStore
{
    private readonly GuardLogService _log;
    private readonly string _settingsPath;

    public ConfigurationStore(GuardLogService log)
    {
        _log = log;

        string directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MonitorPrivacyGuard");

        Directory.CreateDirectory(directory);
        _settingsPath = Path.Combine(directory, "settings.json");
    }

    public GuardConfiguration Load()
    {
        if (!File.Exists(_settingsPath))
        {
            return new GuardConfiguration();
        }

        try
        {
            string json = File.ReadAllText(_settingsPath);
            return JsonSerializer.Deserialize(json, ConfigJsonContext.Default.GuardConfiguration) ?? new GuardConfiguration();
        }
        catch (Exception exception)
        {
            string backupPath = _settingsPath + ".broken-" + DateTimeOffset.Now.ToString("yyyyMMddHHmmss");
            try
            {
                File.Copy(_settingsPath, backupPath, overwrite: true);
            }
            catch (Exception backupException)
            {
                _log.Warning("Config", $"壊れた設定ファイルのバックアップに失敗しました: {backupException.Message}");
            }

            _log.Error("Config", "設定ファイルの読み込みに失敗したため初期設定で起動します", exception);
            return new GuardConfiguration();
        }
    }

    public void Save(GuardConfiguration configuration)
    {
        string json = JsonSerializer.Serialize(configuration, ConfigJsonContext.Default.GuardConfiguration);
        File.WriteAllText(_settingsPath, json);
        _log.Info("Config", "設定を保存しました");
    }
}

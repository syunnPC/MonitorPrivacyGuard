using System;
using System.IO;
using System.Security;
using Microsoft.Win32;
using MonitorPrivacyGuard.Models;

namespace MonitorPrivacyGuard.Services;

public static class StartupRegistrationService
{
    public const string StartMinimizedArgument = "--minimized";

    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "MonitorPrivacyGuard";

    public static void Apply(GuardConfiguration configuration, GuardLogService log)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null)
            {
                log.Warning("Config", "Windows 起動時スタートの設定先を開けませんでした");
                return;
            }

            if (!configuration.StartWithWindows)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                return;
            }

            string? executablePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(executablePath))
            {
                log.Warning("Config", "実行ファイルのパスを取得できないため、Windows 起動時スタートを設定できませんでした");
                return;
            }

            string command = QuoteCommandArgument(executablePath);
            if (configuration.StartMinimized)
            {
                command += " " + StartMinimizedArgument;
            }

            key.SetValue(ValueName, command, RegistryValueKind.String);
        }
        catch (Exception exception) when (
            exception is IOException or
            UnauthorizedAccessException or
            SecurityException or
            ObjectDisposedException)
        {
            log.Error("Config", "Windows 起動時スタートの設定更新に失敗しました", exception);
        }
    }

    private static string QuoteCommandArgument(string value)
    {
        return "\"" + value.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }
}

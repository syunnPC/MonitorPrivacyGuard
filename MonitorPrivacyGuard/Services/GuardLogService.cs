using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using MonitorPrivacyGuard.Models;
using MonitorPrivacyGuard.Serialization;

namespace MonitorPrivacyGuard.Services;

public sealed class GuardLogService
{
    private readonly object _syncRoot = new();
    private readonly string _logPath;

    public GuardLogService()
    {
        string directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MonitorPrivacyGuard");

        Directory.CreateDirectory(directory);
        _logPath = Path.Combine(directory, "guard.log.jsonl");
    }

    public ObservableCollection<GuardLogEntry> Entries { get; } = [];

    public string? LastError { get; private set; }

    public event EventHandler<GuardLogEntry>? EntryWritten;

    public void Trace(string module, string message)
    {
        Write(module, GuardLogLevel.Trace, message);
    }

    public void Info(string module, string message)
    {
        Write(module, GuardLogLevel.Info, message);
    }

    public void Warning(string module, string message)
    {
        Write(module, GuardLogLevel.Warning, message);
    }

    public void Error(string module, string message, Exception? exception = null)
    {
        string fullMessage = exception is null ? message : $"{message}: {exception.Message}";
        Write(module, GuardLogLevel.Error, fullMessage);
    }

    public void Write(
        string module,
        GuardLogLevel level,
        string message,
        string? ruleId = null,
        IntPtr? hwnd = null,
        int? processId = null,
        string? screenId = null)
    {
        GuardLogEntry entry = new(
            DateTimeOffset.Now,
            module,
            level,
            message,
            ruleId,
            hwnd,
            processId,
            screenId);

        lock (_syncRoot)
        {
            if (level >= GuardLogLevel.Error)
            {
                LastError = message;
            }

            GuardLogRecord record = new(
                entry.Timestamp,
                entry.Module,
                entry.Level,
                entry.Message,
                entry.RuleId,
                entry.Hwnd?.ToInt64(),
                entry.ProcessId,
                entry.ScreenId);

            File.AppendAllText(_logPath, JsonSerializer.Serialize(record, LogJsonContext.Default.GuardLogRecord) + Environment.NewLine);
        }

        EntryWritten?.Invoke(this, entry);
    }
}

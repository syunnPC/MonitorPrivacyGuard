using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using MonitorPrivacyGuard.Models;
using MonitorPrivacyGuard.Serialization;

namespace MonitorPrivacyGuard.Services;

public sealed class GuardLogService
{
    private const int MaxEntries = 500;

    private static readonly Mutex s_logFileMutex = new(false, @"Local\MonitorPrivacyGuard.LogFile");
    private static readonly TimeSpan s_logFileLockTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan s_logWriteFailureReportInterval = TimeSpan.FromMinutes(1);

    private readonly object _syncRoot = new();
    private readonly List<GuardLogEntry> _entries = [];
    private readonly string _logPath;
    private DateTimeOffset _nextLogWriteFailureReportAt = DateTimeOffset.MinValue;

    public GuardLogService()
    {
        string directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MonitorPrivacyGuard");

        Directory.CreateDirectory(directory);
        _logPath = Path.Combine(directory, "guard.log.jsonl");
        LoadExistingEntries();
    }

    public IReadOnlyList<GuardLogEntry> Entries => GetRecentEntries();

    public string? LastError { get; private set; }

    public event EventHandler<GuardLogEntry>? EntryWritten;

    public IReadOnlyList<GuardLogEntry> GetRecentEntries(int maxCount = MaxEntries)
    {
        lock (_syncRoot)
        {
            return _entries.Take(Math.Clamp(maxCount, 0, MaxEntries)).ToList();
        }
    }

    public void Clear()
    {
        GuardLogEntry? failureEntry = null;
        lock (_syncRoot)
        {
            _entries.Clear();
            string? failureMessage = TryClearLogFile();
            if (failureMessage is not null)
            {
                failureEntry = AddLogWriteFailureLocked(failureMessage, throttle: false);
            }
        }

        if (failureEntry is not null)
        {
            EntryWritten?.Invoke(this, failureEntry);
        }
    }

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
        string? monitorId = null)
    {
        GuardLogEntry entry = new(
            DateTimeOffset.Now,
            module,
            level,
            message,
            ruleId,
            hwnd,
            processId,
            monitorId);

        GuardLogEntry? failureEntry = null;
        lock (_syncRoot)
        {
            AddEntryLocked(entry);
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
                entry.MonitorId);

            string? failureMessage = TryWriteLogRecord(record);
            if (failureMessage is not null)
            {
                failureEntry = AddLogWriteFailureLocked(failureMessage);
            }
        }

        EntryWritten?.Invoke(this, entry);
        if (failureEntry is not null)
        {
            EntryWritten?.Invoke(this, failureEntry);
        }
    }

    private void LoadExistingEntries()
    {
        List<GuardLogEntry> entries = [];
        string? failureMessage = null;
        bool hasMutex = false;
        try
        {
            hasMutex = TryAcquireLogFileMutex();
            if (!hasMutex)
            {
                failureMessage = "ログファイルのロック取得がタイムアウトしたため、既存ログを読み込めませんでした";
            }
            else if (File.Exists(_logPath))
            {
                entries = ReadRecentEntriesFromFile(out failureMessage);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            failureMessage = $"既存ログの読み込みに失敗しました: {exception.Message}";
        }
        finally
        {
            if (hasMutex)
            {
                s_logFileMutex.ReleaseMutex();
            }
        }

        lock (_syncRoot)
        {
            foreach (GuardLogEntry entry in entries)
            {
                _entries.Add(entry);
            }

            if (failureMessage is not null)
            {
                _ = AddLogWriteFailureLocked(failureMessage, throttle: false);
            }
        }
    }

    private List<GuardLogEntry> ReadRecentEntriesFromFile(out string? failureMessage)
    {
        Queue<GuardLogEntry> recentEntries = [];
        int skippedRecordCount = 0;
        foreach (string line in File.ReadLines(_logPath))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                GuardLogRecord? record = JsonSerializer.Deserialize(line, LogJsonContext.Default.GuardLogRecord);
                if (record is null)
                {
                    skippedRecordCount++;
                    continue;
                }

                if (recentEntries.Count == MaxEntries)
                {
                    _ = recentEntries.Dequeue();
                }

                recentEntries.Enqueue(ToLogEntry(record));
            }
            catch (JsonException)
            {
                skippedRecordCount++;
            }
        }

        failureMessage = skippedRecordCount == 0
            ? null
            : $"ログファイル内の壊れたレコード {skippedRecordCount} 件をスキップしました";
        return recentEntries.Reverse().ToList();
    }

    private string? TryWriteLogRecord(GuardLogRecord record)
    {
        string line = JsonSerializer.Serialize(record, LogJsonContext.Default.GuardLogRecord) + Environment.NewLine;
        bool hasMutex = false;
        try
        {
            try
            {
                hasMutex = s_logFileMutex.WaitOne(s_logFileLockTimeout);
            }
            catch (AbandonedMutexException)
            {
                hasMutex = true;
            }

            if (!hasMutex)
            {
                return "ログファイルのロック取得がタイムアウトしたため、ログをファイルへ保存できませんでした";
            }

            File.AppendAllText(_logPath, line);
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"ログファイルへの書き込みに失敗しました: {exception.Message}";
        }
        finally
        {
            if (hasMutex)
            {
                s_logFileMutex.ReleaseMutex();
            }
        }
    }

    private string? TryClearLogFile()
    {
        bool hasMutex = false;
        try
        {
            hasMutex = TryAcquireLogFileMutex();
            if (!hasMutex)
            {
                return "ログファイルのロック取得がタイムアウトしたため、ログファイルをクリアできませんでした";
            }

            File.WriteAllText(_logPath, string.Empty);
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"ログファイルのクリアに失敗しました: {exception.Message}";
        }
        finally
        {
            if (hasMutex)
            {
                s_logFileMutex.ReleaseMutex();
            }
        }
    }

    private GuardLogEntry? AddLogWriteFailureLocked(string message, bool throttle = true)
    {
        DateTimeOffset now = DateTimeOffset.Now;
        if (throttle && now < _nextLogWriteFailureReportAt)
        {
            return null;
        }

        _nextLogWriteFailureReportAt = now.Add(s_logWriteFailureReportInterval);
        GuardLogEntry entry = new(now, "Log", GuardLogLevel.Warning, message);
        AddEntryLocked(entry);
        return entry;
    }

    private void AddEntryLocked(GuardLogEntry entry)
    {
        _entries.Insert(0, entry);
        while (_entries.Count > MaxEntries)
        {
            _entries.RemoveAt(_entries.Count - 1);
        }
    }

    private static bool TryAcquireLogFileMutex()
    {
        try
        {
            return s_logFileMutex.WaitOne(s_logFileLockTimeout);
        }
        catch (AbandonedMutexException)
        {
            return true;
        }
    }

    private static GuardLogEntry ToLogEntry(GuardLogRecord record)
    {
        return new GuardLogEntry(
            record.Timestamp,
            string.IsNullOrWhiteSpace(record.Module) ? "Log" : record.Module,
            record.Level,
            record.Message ?? string.Empty,
            string.IsNullOrWhiteSpace(record.RuleId) ? null : record.RuleId,
            record.Hwnd.HasValue ? new IntPtr(record.Hwnd.Value) : null,
            record.ProcessId,
            string.IsNullOrWhiteSpace(record.MonitorId) ? null : record.MonitorId);
    }
}

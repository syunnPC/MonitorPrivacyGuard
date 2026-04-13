using System;
using MonitorPrivacyGuard.Models;

namespace MonitorPrivacyGuard.Services;

internal sealed record GuardLogRecord(
    DateTimeOffset Timestamp,
    string Module,
    GuardLogLevel Level,
    string Message,
    string? RuleId,
    long? Hwnd,
    int? ProcessId,
    string? MonitorId);

using System.Collections.Generic;
using System.Text.Json.Serialization;
using MonitorPrivacyGuard.Models;
using MonitorPrivacyGuard.Services;

namespace MonitorPrivacyGuard.Serialization;

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(GuardConfiguration))]
[JsonSerializable(typeof(ElevatedOverlaySnapshotDto))]
internal sealed partial class ConfigJsonContext : JsonSerializerContext;

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(List<NativeRunningWindowDto>))]
[JsonSerializable(typeof(List<NativeMonitorDto>))]
[JsonSerializable(typeof(NativeSnapshotDto))]
internal sealed partial class NativeJsonContext : JsonSerializerContext;

[JsonSerializable(typeof(GuardLogRecord))]
internal sealed partial class LogJsonContext : JsonSerializerContext;

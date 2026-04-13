using System;
using System.Collections.Generic;
using System.Linq;
using MonitorPrivacyGuard.Models;

namespace MonitorPrivacyGuard.Services;

/// <summary>
/// 各ページがサービスにアクセスするための簡易サービスロケータ。
/// MainWindow の初期化時に登録し、各ページから参照する。
/// </summary>
public static class ServiceLocator
{
    public static event EventHandler? ConfigurationChanged;

    public static GuardLogService Log { get; private set; } = null!;

    public static ConfigurationStore ConfigurationStore { get; private set; } = null!;

    public static NativeProtectionEngine Engine { get; private set; } = null!;

    public static GuardConfiguration Configuration { get; set; } = null!;

    public static void Initialize(
        GuardLogService log,
        ConfigurationStore configurationStore,
        NativeProtectionEngine engine,
        GuardConfiguration configuration)
    {
        Log = log;
        ConfigurationStore = configurationStore;
        Engine = engine;
        Configuration = configuration;
    }

    public static void ApplyConfiguration()
    {
        Engine.UpdateConfiguration(Configuration);
        ConfigurationChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void SaveConfiguration()
    {
        PersistConfiguration(applyToEngine: false);
    }

    public static void SaveAndApplyConfiguration()
    {
        PersistConfiguration(applyToEngine: true);
    }

    public static IReadOnlyList<MonitorDescriptor> GetMonitors()
    {
        return Engine.GetMonitors()
            .Select(ApplyMonitorDisplayName)
            .ToList();
    }

    public static void SetMonitorDisplayName(MonitorDescriptor monitor, string displayName)
    {
        Configuration.MonitorNames ??= [];
        string trimmedDisplayName = displayName.Trim();
        RemoveMonitorNameMappings(monitor.IdentityKeys);

        if (!string.IsNullOrWhiteSpace(trimmedDisplayName) &&
            !string.Equals(trimmedDisplayName, monitor.NativeDeviceName, StringComparison.OrdinalIgnoreCase))
        {
            Configuration.MonitorNames.Add(new MonitorNameMapping
            {
                MonitorId = monitor.MonitorId,
                DisplayName = trimmedDisplayName
            });
        }

        SaveConfiguration();
    }

    private static MonitorDescriptor ApplyMonitorDisplayName(MonitorDescriptor monitor)
    {
        MonitorNameMapping? mapping = FindMonitorNameMapping(monitor.IdentityKeys);
        return mapping is null ? monitor : monitor with { DeviceName = mapping.DisplayName };
    }

    private static MonitorNameMapping? FindMonitorNameMapping(IEnumerable<string> identityKeys)
    {
        Configuration.MonitorNames ??= [];
        HashSet<string> normalizedKeys = identityKeys
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .Select(key => key.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return Configuration.MonitorNames.FirstOrDefault(mapping =>
            !string.IsNullOrWhiteSpace(mapping.MonitorId) &&
            normalizedKeys.Contains(mapping.MonitorId.Trim()));
    }

    private static void RemoveMonitorNameMappings(IEnumerable<string> identityKeys)
    {
        Configuration.MonitorNames ??= [];
        HashSet<string> normalizedKeys = identityKeys
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .Select(key => key.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Configuration.MonitorNames.RemoveAll(mapping =>
            string.IsNullOrWhiteSpace(mapping.MonitorId) ||
            normalizedKeys.Contains(mapping.MonitorId.Trim()));
    }

    private static void PersistConfiguration(bool applyToEngine)
    {
        ConfigurationStore.Save(Configuration);
        StartupRegistrationService.Apply(Configuration, Log);
        if (applyToEngine)
        {
            Engine.UpdateConfiguration(Configuration);
        }

        ConfigurationChanged?.Invoke(null, EventArgs.Empty);
    }
}

using MonitorPrivacyGuard.Models;

namespace MonitorPrivacyGuard.Services;

/// <summary>
/// 各ページがサービスにアクセスするための簡易サービスロケータ。
/// MainWindow の初期化時に登録し、各ページから参照する。
/// </summary>
public static class ServiceLocator
{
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
}

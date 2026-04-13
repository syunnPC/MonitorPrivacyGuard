namespace MonitorPrivacyGuard.Models;

public enum ListMode
{
    Whitelist,
    Blacklist
}

public enum EffectType
{
    SolidFill,
    Blur,
    PseudoTransparentExperimental
}

public enum GuardLogLevel
{
    Trace,
    Info,
    Warning,
    Error,
    Critical
}

public enum CloseButtonBehavior
{
    Ask,
    MinimizeToTray,
    ExitApplication
}

public enum AppThemeMode
{
    System,
    Dark,
    Light
}

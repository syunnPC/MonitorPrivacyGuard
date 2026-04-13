#pragma once

#ifdef MONITORPRIVACYGUARDCORE_EXPORTS
#define MPG_API extern "C" __declspec(dllexport)
#else
#define MPG_API extern "C" __declspec(dllimport)
#endif

using MpgLogCallback = void(__stdcall*)(
    int level,
    const wchar_t* module,
    const wchar_t* message,
    const wchar_t* ruleId,
    long long hwnd,
    int processId,
    const wchar_t* monitorId);

MPG_API int __stdcall MpgStart();
MPG_API int __stdcall MpgStop();
MPG_API int __stdcall MpgSetLogCallback(MpgLogCallback callback);
MPG_API int __stdcall MpgSetProtectionEnabled(int isEnabled);
MPG_API int __stdcall MpgSetEvaluationInterval(int intervalMs);
MPG_API int __stdcall MpgSetIntegrityFilter(int filter);
MPG_API int __stdcall MpgClearRules();
MPG_API int __stdcall MpgAddRule(
    const wchar_t* ruleId,
    const wchar_t* displayName,
    const wchar_t* executablePath,
    int listMode,
    const wchar_t* targetMonitors,
    int effectType,
    const wchar_t* solidColor,
    int opacity,
    int blurRadius,
    int isEnabled);
MPG_API int __stdcall MpgRequestEvaluation();
MPG_API wchar_t* __stdcall MpgGetRunningWindowsJson();
MPG_API wchar_t* __stdcall MpgGetMonitorsJson();
MPG_API wchar_t* __stdcall MpgGetSnapshotJson();
MPG_API void __stdcall MpgFreeString(wchar_t* value);

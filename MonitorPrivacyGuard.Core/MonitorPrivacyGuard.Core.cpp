#include "MonitorPrivacyGuard.Core.h"

#include <windows.h>
#include <dwmapi.h>
#include <objbase.h>

#include <algorithm>
#include <cwctype>
#include <filesystem>
#include <map>
#include <memory>
#include <mutex>
#include <optional>
#include <ranges>
#include <set>
#include <sstream>
#include <stdexcept>
#include <string>
#include <string_view>
#include <unordered_map>
#include <vector>

#pragma comment(lib, "dwmapi.lib")

namespace
{
constexpr int DwmwaExtendedFrameBounds = 9;
constexpr int DwmwaCloaked = 14;
constexpr UINT_PTR EvaluationTimerId = 100;
constexpr UINT WmEvaluate = WM_APP + 1;
constexpr wchar_t OverlayWindowClassName[] = L"MonitorPrivacyGuard.Core.Overlay";
constexpr wchar_t EngineWindowClassName[] = L"MonitorPrivacyGuard.Core.Engine";

enum class ListMode
{
    Whitelist = 0,
    Blacklist = 1
};

enum class EffectType
{
    SolidFill = 0,
    Blur = 1,
    PseudoTransparentExperimental = 2
};

enum class LogLevel
{
    Trace = 0,
    Info = 1,
    Warning = 2,
    Error = 3,
    Critical = 4
};

struct NativeRect
{
    int Left{};
    int Top{};
    int Right{};
    int Bottom{};

    [[nodiscard]] int Width() const noexcept
    {
        return std::max(0, Right - Left);
    }

    [[nodiscard]] int Height() const noexcept
    {
        return std::max(0, Bottom - Top);
    }

    [[nodiscard]] bool IsEmpty() const noexcept
    {
        return Width() <= 0 || Height() <= 0;
    }
};

struct EffectParameters
{
    std::wstring SolidColor{ L"#101010" };
    int Opacity{ 230 };
    int BlurRadius{ 24 };
};

struct AppRule
{
    std::wstring RuleId{};
    std::wstring DisplayName{};
    std::wstring ExecutablePath{};
    ListMode RuleListMode{ ListMode::Blacklist };
    std::set<std::wstring> TargetScreens{};
    EffectType RuleEffectType{ EffectType::SolidFill };
    EffectParameters Effect{};
    bool IsEnabled{ true };
};

struct ScreenDescriptor
{
    std::wstring ScreenId{};
    std::wstring DeviceName{};
    std::wstring RawDeviceName{};
    NativeRect Bounds{};
    NativeRect WorkArea{};
    bool IsPrimary{};
    int TopologyGeneration{};
};

struct RunningWindowInfo
{
    HWND Hwnd{};
    int ProcessId{};
    std::wstring ExecutablePath{};
    std::wstring DisplayName{};
    std::wstring WindowTitle{};
    NativeRect Bounds{};
};

struct ProtectedWindowStatus
{
    std::wstring RuleId{};
    int ProcessId{};
    HWND Hwnd{};
    std::wstring WindowTitle{};
    NativeRect CurrentBounds{};
    std::vector<std::wstring> IntersectingScreens{};
    EffectType RuleEffectType{ EffectType::SolidFill };
};

struct EngineSnapshot
{
    int RuleCount{};
    int TrackedWindowCount{};
    int OverlayCount{};
    std::wstring LastError{};
    std::vector<ProtectedWindowStatus> Windows{};
};

[[nodiscard]] std::wstring ToWide(const wchar_t* value)
{
    return value == nullptr ? std::wstring{} : std::wstring{ value };
}

[[nodiscard]] std::wstring ToLower(std::wstring value)
{
    std::ranges::transform(value, value.begin(), [](wchar_t character) {
        return static_cast<wchar_t>(std::towlower(character));
        });
    return value;
}

[[nodiscard]] std::wstring NormalizePath(std::wstring_view path)
{
    if (path.empty())
    {
        return {};
    }

    try
    {
        return ToLower(std::filesystem::weakly_canonical(std::filesystem::path{ path }).wstring());
    }
    catch (...)
    {
        return ToLower(std::wstring{ path });
    }
}

[[nodiscard]] NativeRect Intersect(const NativeRect& first, const NativeRect& second) noexcept
{
    const int left = std::max(first.Left, second.Left);
    const int top = std::max(first.Top, second.Top);
    const int right = std::min(first.Right, second.Right);
    const int bottom = std::min(first.Bottom, second.Bottom);
    return right <= left || bottom <= top ? NativeRect{} : NativeRect{ left, top, right, bottom };
}

[[nodiscard]] std::wstring JsonEscape(std::wstring_view value)
{
    std::wstring escaped;
    escaped.reserve(value.size() + 8);

    for (const wchar_t character : value)
    {
        switch (character)
        {
        case L'\\':
            escaped += L"\\\\";
            break;
        case L'"':
            escaped += L"\\\"";
            break;
        case L'\n':
            escaped += L"\\n";
            break;
        case L'\r':
            escaped += L"\\r";
            break;
        case L'\t':
            escaped += L"\\t";
            break;
        default:
            escaped += character;
            break;
        }
    }

    return escaped;
}

void AppendJsonString(std::wstringstream& stream, std::wstring_view value)
{
    stream << L'"' << JsonEscape(value) << L'"';
}

void AppendRectJson(std::wstringstream& stream, const NativeRect& rect)
{
    stream << L"{\"Left\":" << rect.Left << L",\"Top\":" << rect.Top
        << L",\"Right\":" << rect.Right << L",\"Bottom\":" << rect.Bottom << L"}";
}

[[nodiscard]] wchar_t* AllocateString(const std::wstring& value)
{
    const size_t bytes = (value.size() + 1) * sizeof(wchar_t);
    auto* buffer = static_cast<wchar_t*>(CoTaskMemAlloc(bytes));
    if (buffer == nullptr)
    {
        return nullptr;
    }

    std::memcpy(buffer, value.c_str(), bytes);
    return buffer;
}

[[nodiscard]] COLORREF ParseColorRef(std::wstring_view value)
{
    std::wstring normalized{ value };
    if (!normalized.empty() && normalized.front() == L'#')
    {
        normalized.erase(normalized.begin());
    }

    if (normalized.size() == 3)
    {
        std::wstring expanded;
        for (const wchar_t character : normalized)
        {
            expanded.push_back(character);
            expanded.push_back(character);
        }
        normalized = expanded;
    }

    if (normalized.size() != 6)
    {
        return RGB(16, 16, 16);
    }

    try
    {
        const unsigned long rgb = std::stoul(normalized, nullptr, 16);
        return RGB((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
    }
    catch (...)
    {
        return RGB(16, 16, 16);
    }
}

[[nodiscard]] std::vector<std::wstring> SplitPipeList(std::wstring_view value)
{
    std::vector<std::wstring> parts;
    std::wstring current;

    for (const wchar_t character : value)
    {
        if (character == L'|')
        {
            if (!current.empty())
            {
                parts.push_back(current);
                current.clear();
            }
            continue;
        }

        current.push_back(character);
    }

    if (!current.empty())
    {
        parts.push_back(current);
    }

    return parts;
}

[[nodiscard]] std::wstring GetWindowTitle(HWND hwnd)
{
    const int length = GetWindowTextLengthW(hwnd);
    if (length <= 0)
    {
        return {};
    }

    std::wstring title(static_cast<size_t>(length) + 1, L'\0');
    const int copied = GetWindowTextW(hwnd, title.data(), static_cast<int>(title.size()));
    if (copied <= 0)
    {
        return {};
    }

    title.resize(static_cast<size_t>(copied));
    return title;
}

[[nodiscard]] std::wstring GetProcessImagePath(DWORD processId)
{
    HANDLE process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, processId);
    if (process == nullptr)
    {
        return {};
    }

    std::wstring path(32768, L'\0');
    DWORD size = static_cast<DWORD>(path.size());
    const BOOL result = QueryFullProcessImageNameW(process, 0, path.data(), &size);
    CloseHandle(process);

    if (!result || size == 0)
    {
        return {};
    }

    path.resize(size);
    return path;
}

[[nodiscard]] NativeRect GetWindowBounds(HWND hwnd)
{
    RECT rect{};
    if (SUCCEEDED(DwmGetWindowAttribute(hwnd, DwmwaExtendedFrameBounds, &rect, sizeof(rect))))
    {
        NativeRect nativeRect{ rect.left, rect.top, rect.right, rect.bottom };
        if (!nativeRect.IsEmpty())
        {
            return nativeRect;
        }
    }

    if (GetWindowRect(hwnd, &rect))
    {
        return NativeRect{ rect.left, rect.top, rect.right, rect.bottom };
    }

    return {};
}

[[nodiscard]] bool IsCloaked(HWND hwnd)
{
    int cloaked = 0;
    return SUCCEEDED(DwmGetWindowAttribute(hwnd, DwmwaCloaked, &cloaked, sizeof(cloaked))) && cloaked != 0;
}

[[nodiscard]] std::wstring GetFileStem(std::wstring_view path)
{
    try
    {
        return std::filesystem::path{ path }.stem().wstring();
    }
    catch (...)
    {
        return {};
    }
}

class LogSink final
{
public:
    void SetCallback(MpgLogCallback callback)
    {
        std::scoped_lock lock{ m_mutex };
        m_callback = callback;
    }

    void Write(LogLevel level, std::wstring_view module, std::wstring_view message, std::wstring_view ruleId = {}, HWND hwnd = nullptr, int processId = 0, std::wstring_view screenId = {})
    {
        MpgLogCallback callback = nullptr;
        {
            std::scoped_lock lock{ m_mutex };
            callback = m_callback;
            if (level >= LogLevel::Error)
            {
                m_lastError = std::wstring{ message };
            }
        }

        if (callback != nullptr)
        {
            const std::wstring moduleValue{ module };
            const std::wstring messageValue{ message };
            const std::wstring ruleIdValue{ ruleId };
            const std::wstring screenIdValue{ screenId };
            callback(static_cast<int>(level), moduleValue.c_str(), messageValue.c_str(), ruleIdValue.c_str(), reinterpret_cast<long long>(hwnd), processId, screenIdValue.c_str());
        }
    }

    [[nodiscard]] std::wstring LastError() const
    {
        std::scoped_lock lock{ m_mutex };
        return m_lastError;
    }

private:
    mutable std::mutex m_mutex;
    MpgLogCallback m_callback{};
    std::wstring m_lastError{};
};

LogSink g_log;

class OverlayWindow final
{
public:
    OverlayWindow(const NativeRect& rect, const EffectParameters& effect)
        : m_rect{ rect },
        m_color{ ParseColorRef(effect.SolidColor) },
        m_opacity{ static_cast<BYTE>(std::clamp(effect.Opacity, 0, 255)) }
    {
        EnsureWindowClass();
        constexpr DWORD extendedStyle = WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT | WS_EX_TOPMOST;
        m_hwnd = CreateWindowExW(extendedStyle, OverlayWindowClassName, L"Monitor Privacy Guard Overlay", WS_POPUP, rect.Left, rect.Top, rect.Width(), rect.Height(), nullptr, nullptr, GetModuleHandleW(nullptr), nullptr);
        if (m_hwnd == nullptr)
        {
            throw std::runtime_error{ "CreateWindowExW failed" };
        }

        {
            std::scoped_lock lock{ s_colorMutex };
            s_colors[m_hwnd] = m_color;
        }

        ApplyLayeredAttributes();
        Show();
        PaintNow();
    }

    OverlayWindow(const OverlayWindow&) = delete;
    OverlayWindow& operator=(const OverlayWindow&) = delete;

    ~OverlayWindow()
    {
        Destroy();
    }

    void Update(const NativeRect& rect, const EffectParameters& effect)
    {
        m_rect = rect;
        m_color = ParseColorRef(effect.SolidColor);
        m_opacity = static_cast<BYTE>(std::clamp(effect.Opacity, 0, 255));

        {
            std::scoped_lock lock{ s_colorMutex };
            s_colors[m_hwnd] = m_color;
        }

        ApplyLayeredAttributes();
        Show();
        PaintNow();
    }

private:
    static void EnsureWindowClass()
    {
        static bool isRegistered = false;
        if (isRegistered)
        {
            return;
        }

        WNDCLASSEXW windowClass{};
        windowClass.cbSize = sizeof(windowClass);
        windowClass.lpfnWndProc = WindowProc;
        windowClass.hInstance = GetModuleHandleW(nullptr);
        windowClass.lpszClassName = OverlayWindowClassName;

        if (RegisterClassExW(&windowClass) == 0)
        {
            const DWORD error = GetLastError();
            if (error != ERROR_CLASS_ALREADY_EXISTS)
            {
                throw std::runtime_error{ "RegisterClassExW failed" };
            }
        }

        isRegistered = true;
    }

    static LRESULT CALLBACK WindowProc(HWND hwnd, UINT message, WPARAM wParam, LPARAM lParam)
    {
        if (message == WM_PAINT)
        {
            PAINTSTRUCT paint{};
            HDC hdc = BeginPaint(hwnd, &paint);
            if (hdc != nullptr)
            {
                RECT clientRect{};
                GetClientRect(hwnd, &clientRect);
                COLORREF color = RGB(16, 16, 16);

                {
                    std::scoped_lock lock{ s_colorMutex };
                    if (const auto iterator = s_colors.find(hwnd); iterator != s_colors.end())
                    {
                        color = iterator->second;
                    }
                }

                HBRUSH brush = CreateSolidBrush(color);
                if (brush != nullptr)
                {
                    FillRect(hdc, &clientRect, brush);
                    DeleteObject(brush);
                }
            }

            EndPaint(hwnd, &paint);
            return 0;
        }

        if (message == WM_DESTROY)
        {
            std::scoped_lock lock{ s_colorMutex };
            s_colors.erase(hwnd);
        }

        return DefWindowProcW(hwnd, message, wParam, lParam);
    }

    void ApplyLayeredAttributes() const
    {
        SetLayeredWindowAttributes(m_hwnd, 0, m_opacity, LWA_ALPHA);
    }

    void Show() const
    {
        SetWindowPos(m_hwnd, HWND_TOPMOST, m_rect.Left, m_rect.Top, m_rect.Width(), m_rect.Height(), SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_SHOWWINDOW);
        ShowWindow(m_hwnd, SW_SHOWNOACTIVATE);
    }

    void PaintNow() const
    {
        InvalidateRect(m_hwnd, nullptr, TRUE);
        UpdateWindow(m_hwnd);
    }

    void Destroy() noexcept
    {
        if (m_hwnd != nullptr)
        {
            DestroyWindow(m_hwnd);
            m_hwnd = nullptr;
        }
    }

    HWND m_hwnd{};
    NativeRect m_rect{};
    COLORREF m_color{};
    BYTE m_opacity{};

    static std::mutex s_colorMutex;
    static std::unordered_map<HWND, COLORREF> s_colors;
};

std::mutex OverlayWindow::s_colorMutex;
std::unordered_map<HWND, COLORREF> OverlayWindow::s_colors;

class ProtectionEngine final
{
public:
    int Start()
    {
        std::scoped_lock lock{ m_mutex };
        if (m_isStarted)
        {
            return 0;
        }

        EnsureEngineWindowClass();
        m_messageWindow = CreateWindowExW(0, EngineWindowClassName, L"Monitor Privacy Guard Core", 0, 0, 0, 0, 0, HWND_MESSAGE, nullptr, GetModuleHandleW(nullptr), this);
        if (m_messageWindow == nullptr)
        {
            g_log.Write(LogLevel::Error, L"ProtectionCore", L"Core message window の作成に失敗しました");
            return static_cast<int>(GetLastError());
        }

        m_hook = SetWinEventHook(EVENT_OBJECT_CREATE, EVENT_OBJECT_LOCATIONCHANGE, nullptr, WinEventProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        g_log.Write(m_hook == nullptr ? LogLevel::Warning : LogLevel::Info, L"WindowTracking", m_hook == nullptr ? L"WinEvent hook の開始に失敗しました。タイマー評価で追従します。" : L"WinEvent hook を開始しました");
        SetTimer(m_messageWindow, EvaluationTimerId, 1000, nullptr);
        m_isStarted = true;
        PostEvaluate();
        return 0;
    }

    int Stop()
    {
        std::scoped_lock lock{ m_mutex };
        if (m_hook != nullptr)
        {
            UnhookWinEvent(m_hook);
            m_hook = nullptr;
        }

        if (m_messageWindow != nullptr)
        {
            KillTimer(m_messageWindow, EvaluationTimerId);
            DestroyWindow(m_messageWindow);
            m_messageWindow = nullptr;
        }

        m_overlays.clear();
        m_isStarted = false;
        return 0;
    }

    void SetProtectionEnabled(bool isEnabled)
    {
        std::scoped_lock lock{ m_mutex };
        m_isProtectionEnabled = isEnabled;
        PostEvaluate();
    }

    void ClearRules()
    {
        std::scoped_lock lock{ m_mutex };
        m_rules.clear();
        PostEvaluate();
    }

    void AddRule(AppRule rule)
    {
        std::scoped_lock lock{ m_mutex };
        m_rules.push_back(std::move(rule));
        PostEvaluate();
    }

    void RequestEvaluation()
    {
        std::scoped_lock lock{ m_mutex };
        PostEvaluate();
    }

    [[nodiscard]] std::wstring GetRunningWindowsJson() const
    {
        const auto windows = EnumerateWindows();
        std::wstringstream stream;
        stream << L'[';
        for (size_t index = 0; index < windows.size(); ++index)
        {
            const RunningWindowInfo& window = windows[index];
            if (index > 0)
            {
                stream << L',';
            }

            stream << L"{\"Hwnd\":" << reinterpret_cast<long long>(window.Hwnd)
                << L",\"ProcessId\":" << window.ProcessId << L",\"ExecutablePath\":";
            AppendJsonString(stream, window.ExecutablePath);
            stream << L",\"DisplayName\":";
            AppendJsonString(stream, window.DisplayName);
            stream << L",\"WindowTitle\":";
            AppendJsonString(stream, window.WindowTitle);
            stream << L",\"Bounds\":";
            AppendRectJson(stream, window.Bounds);
            stream << L'}';
        }
        stream << L']';
        return stream.str();
    }

    [[nodiscard]] std::wstring GetScreensJson()
    {
        const auto screens = EnumerateScreens();
        std::wstringstream stream;
        stream << L'[';
        for (size_t index = 0; index < screens.size(); ++index)
        {
            const ScreenDescriptor& screen = screens[index];
            if (index > 0)
            {
                stream << L',';
            }

            stream << L"{\"ScreenId\":";
            AppendJsonString(stream, screen.ScreenId);
            stream << L",\"DeviceName\":";
            AppendJsonString(stream, screen.DeviceName);
            stream << L",\"Bounds\":";
            AppendRectJson(stream, screen.Bounds);
            stream << L",\"WorkArea\":";
            AppendRectJson(stream, screen.WorkArea);
            stream << L",\"IsPrimary\":" << (screen.IsPrimary ? L"true" : L"false")
                << L",\"TopologyGeneration\":" << screen.TopologyGeneration << L'}';
        }
        stream << L']';
        return stream.str();
    }

    [[nodiscard]] std::wstring GetSnapshotJson() const
    {
        std::scoped_lock lock{ m_mutex };
        std::wstringstream stream;
        stream << L"{\"RuleCount\":" << m_snapshot.RuleCount
            << L",\"TrackedWindowCount\":" << m_snapshot.TrackedWindowCount
            << L",\"OverlayCount\":" << m_snapshot.OverlayCount
            << L",\"LastError\":";
        AppendJsonString(stream, m_snapshot.LastError);
        stream << L",\"Windows\":[";
        for (size_t index = 0; index < m_snapshot.Windows.size(); ++index)
        {
            const ProtectedWindowStatus& status = m_snapshot.Windows[index];
            if (index > 0)
            {
                stream << L',';
            }

            stream << L"{\"RuleId\":";
            AppendJsonString(stream, status.RuleId);
            stream << L",\"ProcessId\":" << status.ProcessId << L",\"Hwnd\":" << reinterpret_cast<long long>(status.Hwnd) << L",\"WindowTitle\":";
            AppendJsonString(stream, status.WindowTitle);
            stream << L",\"CurrentBounds\":";
            AppendRectJson(stream, status.CurrentBounds);
            stream << L",\"IntersectingScreens\":[";
            for (size_t screenIndex = 0; screenIndex < status.IntersectingScreens.size(); ++screenIndex)
            {
                if (screenIndex > 0)
                {
                    stream << L',';
                }
                AppendJsonString(stream, status.IntersectingScreens[screenIndex]);
            }
            stream << L"],\"EffectType\":" << static_cast<int>(status.RuleEffectType) << L'}';
        }
        stream << L"]}";
        return stream.str();
    }

    void EvaluateFromMessage()
    {
        if (!m_mutex.try_lock())
        {
            return;
        }

        std::unique_lock lock{ m_mutex, std::adopt_lock };
        EvaluateCore();
    }

    void PostEvaluate()
    {
        if (m_messageWindow != nullptr)
        {
            PostMessageW(m_messageWindow, WmEvaluate, 0, 0);
        }
    }

private:
    struct EnumWindowsContext
    {
        std::vector<RunningWindowInfo>* Windows{};
    };

    static BOOL CALLBACK EnumWindowsCallback(HWND hwnd, LPARAM lParam)
    {
        auto* context = reinterpret_cast<EnumWindowsContext*>(lParam);
        if (context != nullptr && context->Windows != nullptr)
        {
            if (auto window = TryGetWindow(hwnd))
            {
                context->Windows->push_back(std::move(*window));
            }
        }
        return TRUE;
    }

    static std::optional<RunningWindowInfo> TryGetWindow(HWND hwnd)
    {
        if (hwnd == nullptr || !IsWindow(hwnd) || !IsWindowVisible(hwnd) || IsCloaked(hwnd))
        {
            return std::nullopt;
        }

        DWORD processId = 0;
        GetWindowThreadProcessId(hwnd, &processId);
        if (processId == 0 || processId == GetCurrentProcessId())
        {
            return std::nullopt;
        }

        std::wstring title = GetWindowTitle(hwnd);
        if (title.empty())
        {
            return std::nullopt;
        }

        NativeRect bounds = GetWindowBounds(hwnd);
        std::wstring executablePath = GetProcessImagePath(processId);
        if (bounds.IsEmpty() || executablePath.empty())
        {
            return std::nullopt;
        }

        return RunningWindowInfo{ hwnd, static_cast<int>(processId), executablePath, GetFileStem(executablePath), title, bounds };
    }

    [[nodiscard]] static std::vector<RunningWindowInfo> EnumerateWindows()
    {
        std::vector<RunningWindowInfo> windows;
        EnumWindowsContext context{ &windows };
        EnumWindows(EnumWindowsCallback, reinterpret_cast<LPARAM>(&context));
        std::ranges::sort(windows, [](const RunningWindowInfo& first, const RunningWindowInfo& second) {
            return first.DisplayName == second.DisplayName ? first.WindowTitle < second.WindowTitle : first.DisplayName < second.DisplayName;
            });
        return windows;
    }

    struct EnumMonitorContext
    {
        std::vector<ScreenDescriptor>* Screens{};
        int Generation{};
    };

    static BOOL CALLBACK MonitorEnumCallback(HMONITOR monitor, HDC, LPRECT, LPARAM data)
    {
        auto* context = reinterpret_cast<EnumMonitorContext*>(data);
        if (context == nullptr || context->Screens == nullptr)
        {
            return TRUE;
        }

        MONITORINFOEXW monitorInfo{};
        monitorInfo.cbSize = sizeof(monitorInfo);
        if (GetMonitorInfoW(monitor, &monitorInfo))
        {
            std::wstring deviceName{ monitorInfo.szDevice };
            context->Screens->push_back(ScreenDescriptor{
                deviceName,
                deviceName,
                deviceName,
                NativeRect{ monitorInfo.rcMonitor.left, monitorInfo.rcMonitor.top, monitorInfo.rcMonitor.right, monitorInfo.rcMonitor.bottom },
                NativeRect{ monitorInfo.rcWork.left, monitorInfo.rcWork.top, monitorInfo.rcWork.right, monitorInfo.rcWork.bottom },
                (monitorInfo.dwFlags & MONITORINFOF_PRIMARY) != 0,
                context->Generation });
        }

        return TRUE;
    }

    [[nodiscard]] std::vector<ScreenDescriptor> EnumerateScreens()
    {
        std::vector<ScreenDescriptor> screens;
        ++m_topologyGeneration;
        EnumMonitorContext context{ &screens, m_topologyGeneration };
        EnumDisplayMonitors(nullptr, nullptr, MonitorEnumCallback, reinterpret_cast<LPARAM>(&context));

        std::ranges::sort(screens, [](const ScreenDescriptor& first, const ScreenDescriptor& second) {
            return first.RawDeviceName < second.RawDeviceName;
            });

        for (size_t index = 0; index < screens.size(); ++index)
        {
            std::wstring normalizedName = std::to_wstring(index + 1);
            screens[index].ScreenId = normalizedName;
            screens[index].DeviceName = normalizedName;
        }

        return screens;
    }

    static LRESULT CALLBACK EngineWindowProc(HWND hwnd, UINT message, WPARAM wParam, LPARAM lParam)
    {
        if (message == WM_NCCREATE)
        {
            const auto* createStruct = reinterpret_cast<CREATESTRUCTW*>(lParam);
            SetWindowLongPtrW(hwnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(createStruct->lpCreateParams));
        }

        auto* engine = reinterpret_cast<ProtectionEngine*>(GetWindowLongPtrW(hwnd, GWLP_USERDATA));
        if (engine != nullptr && (message == WmEvaluate || (message == WM_TIMER && wParam == EvaluationTimerId)))
        {
            engine->EvaluateFromMessage();
            return 0;
        }

        return DefWindowProcW(hwnd, message, wParam, lParam);
    }

    static void CALLBACK WinEventProc(HWINEVENTHOOK, DWORD, HWND hwnd, LONG objectId, LONG, DWORD, DWORD)
    {
        if (objectId == OBJID_WINDOW && hwnd != nullptr && s_engine != nullptr)
        {
            s_engine->PostEvaluate();
        }
    }

    static void EnsureEngineWindowClass()
    {
        static bool isRegistered = false;
        if (isRegistered)
        {
            return;
        }

        WNDCLASSEXW windowClass{};
        windowClass.cbSize = sizeof(windowClass);
        windowClass.lpfnWndProc = EngineWindowProc;
        windowClass.hInstance = GetModuleHandleW(nullptr);
        windowClass.lpszClassName = EngineWindowClassName;

        if (RegisterClassExW(&windowClass) == 0)
        {
            const DWORD error = GetLastError();
            if (error != ERROR_CLASS_ALREADY_EXISTS)
            {
                throw std::runtime_error{ "RegisterClassExW failed" };
            }
        }

        isRegistered = true;
    }

    [[nodiscard]] const AppRule* FindRule(const std::vector<AppRule>& rules, std::wstring_view executablePath) const
    {
        const std::wstring normalizedPath = NormalizePath(executablePath);
        for (const AppRule& rule : rules)
        {
            if (rule.IsEnabled && NormalizePath(rule.ExecutablePath) == normalizedPath)
            {
                return &rule;
            }
        }
        return nullptr;
    }

    [[nodiscard]] static std::vector<ScreenDescriptor> GetForbiddenScreens(const AppRule& rule, const std::vector<ScreenDescriptor>& screens)
    {
        std::vector<ScreenDescriptor> forbiddenScreens;
        for (const ScreenDescriptor& screen : screens)
        {
            const bool isSelected = rule.TargetScreens.contains(screen.ScreenId) || rule.TargetScreens.contains(screen.RawDeviceName);
            if ((rule.RuleListMode == ListMode::Blacklist && isSelected) || (rule.RuleListMode == ListMode::Whitelist && !isSelected))
            {
                forbiddenScreens.push_back(screen);
            }
        }
        return forbiddenScreens;
    }

    void EvaluateCore()
    {
        if (!m_isProtectionEnabled)
        {
            m_overlays.clear();
            m_snapshot = EngineSnapshot{ static_cast<int>(m_rules.size()), 0, 0, g_log.LastError(), {} };
            return;
        }

        const std::vector<AppRule> rules = m_rules;
        const std::vector<ScreenDescriptor> screens = EnumerateScreens();
        const std::vector<RunningWindowInfo> windows = EnumerateWindows();
        std::map<std::wstring, std::pair<NativeRect, EffectParameters>> overlayUpdates;
        std::vector<ProtectedWindowStatus> statuses;

        for (const RunningWindowInfo& window : windows)
        {
            const AppRule* rule = FindRule(rules, window.ExecutablePath);
            if (rule == nullptr)
            {
                continue;
            }

            const NativeRect bounds = GetWindowBounds(window.Hwnd);
            if (bounds.IsEmpty())
            {
                continue;
            }

            std::vector<std::wstring> intersectingScreens;
            for (const ScreenDescriptor& screen : GetForbiddenScreens(*rule, screens))
            {
                const NativeRect intersection = Intersect(bounds, screen.Bounds);
                if (intersection.IsEmpty())
                {
                    continue;
                }

                intersectingScreens.push_back(screen.ScreenId);
                std::wstringstream key;
                key << std::hex << reinterpret_cast<unsigned long long>(window.Hwnd) << L':' << rule->RuleId << L':' << screen.ScreenId;
                overlayUpdates[key.str()] = { intersection, rule->Effect };
            }

            if (!intersectingScreens.empty())
            {
                if (rule->RuleEffectType != EffectType::SolidFill && !m_fallbackLoggedRuleIds.contains(rule->RuleId))
                {
                    m_fallbackLoggedRuleIds.insert(rule->RuleId);
                    g_log.Write(LogLevel::Warning, L"Effect", L"選択された効果は MVP では単色塗りへフォールバックします", rule->RuleId, window.Hwnd, window.ProcessId);
                }

                statuses.push_back(ProtectedWindowStatus{ rule->RuleId, window.ProcessId, window.Hwnd, window.WindowTitle, bounds, std::move(intersectingScreens), rule->RuleEffectType });
            }
        }

        for (auto iterator = m_overlays.begin(); iterator != m_overlays.end();)
        {
            iterator = overlayUpdates.contains(iterator->first) ? std::next(iterator) : m_overlays.erase(iterator);
        }

        for (const auto& [key, update] : overlayUpdates)
        {
            try
            {
                if (auto iterator = m_overlays.find(key); iterator != m_overlays.end())
                {
                    iterator->second->Update(update.first, update.second);
                }
                else
                {
                    m_overlays[key] = std::make_unique<OverlayWindow>(update.first, update.second);
                }
            }
            catch (...)
            {
                g_log.Write(LogLevel::Error, L"Overlay", L"オーバーレイの生成または更新に失敗しました");
            }
        }

        m_snapshot = EngineSnapshot{ static_cast<int>(rules.size()), static_cast<int>(statuses.size()), static_cast<int>(m_overlays.size()), g_log.LastError(), std::move(statuses) };
    }

    mutable std::mutex m_mutex;
    bool m_isStarted{};
    bool m_isProtectionEnabled{ true };
    HWND m_messageWindow{};
    HWINEVENTHOOK m_hook{};
    int m_topologyGeneration{};
    std::vector<AppRule> m_rules{};
    std::set<std::wstring> m_fallbackLoggedRuleIds{};
    std::map<std::wstring, std::unique_ptr<OverlayWindow>> m_overlays{};
    EngineSnapshot m_snapshot{};

public:
    static ProtectionEngine* s_engine;
};

ProtectionEngine* ProtectionEngine::s_engine = nullptr;
ProtectionEngine g_engine;

[[nodiscard]] AppRule CreateRule(
    const wchar_t* ruleId,
    const wchar_t* displayName,
    const wchar_t* executablePath,
    int listMode,
    const wchar_t* targetScreens,
    int effectType,
    const wchar_t* solidColor,
    int opacity,
    int blurRadius,
    int isEnabled)
{
    AppRule rule;
    rule.RuleId = ToWide(ruleId);
    rule.DisplayName = ToWide(displayName);
    rule.ExecutablePath = ToWide(executablePath);
    rule.RuleListMode = listMode == 0 ? ListMode::Whitelist : ListMode::Blacklist;
    rule.RuleEffectType = static_cast<EffectType>(std::clamp(effectType, 0, 2));
    rule.Effect.SolidColor = ToWide(solidColor);
    rule.Effect.Opacity = std::clamp(opacity, 0, 255);
    rule.Effect.BlurRadius = std::max(0, blurRadius);
    rule.IsEnabled = isEnabled != 0;

    for (const std::wstring& screen : SplitPipeList(ToWide(targetScreens)))
    {
        rule.TargetScreens.insert(screen);
    }

    return rule;
}
}

BOOL APIENTRY DllMain(HMODULE, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        ProtectionEngine::s_engine = &g_engine;
    }
    else if (reason == DLL_PROCESS_DETACH)
    {
        g_engine.Stop();
        ProtectionEngine::s_engine = nullptr;
    }

    return TRUE;
}

int __stdcall MpgStart()
{
    return g_engine.Start();
}

int __stdcall MpgStop()
{
    return g_engine.Stop();
}

int __stdcall MpgSetLogCallback(MpgLogCallback callback)
{
    g_log.SetCallback(callback);
    return 0;
}

int __stdcall MpgSetProtectionEnabled(int isEnabled)
{
    g_engine.SetProtectionEnabled(isEnabled != 0);
    return 0;
}

int __stdcall MpgClearRules()
{
    g_engine.ClearRules();
    return 0;
}

int __stdcall MpgAddRule(
    const wchar_t* ruleId,
    const wchar_t* displayName,
    const wchar_t* executablePath,
    int listMode,
    const wchar_t* targetScreens,
    int effectType,
    const wchar_t* solidColor,
    int opacity,
    int blurRadius,
    int isEnabled)
{
    g_engine.AddRule(CreateRule(ruleId, displayName, executablePath, listMode, targetScreens, effectType, solidColor, opacity, blurRadius, isEnabled));
    return 0;
}

int __stdcall MpgRequestEvaluation()
{
    g_engine.RequestEvaluation();
    return 0;
}

wchar_t* __stdcall MpgGetRunningWindowsJson()
{
    return AllocateString(g_engine.GetRunningWindowsJson());
}

wchar_t* __stdcall MpgGetScreensJson()
{
    return AllocateString(g_engine.GetScreensJson());
}

wchar_t* __stdcall MpgGetSnapshotJson()
{
    return AllocateString(g_engine.GetSnapshotJson());
}

void __stdcall MpgFreeString(wchar_t* value)
{
    CoTaskMemFree(value);
}

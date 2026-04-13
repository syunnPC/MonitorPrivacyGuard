#include "MonitorPrivacyGuard.Core.hpp"

#include <windows.h>
#include <dwmapi.h>
#include <setupapi.h>
#include <objbase.h>

#include <algorithm>
#include <atomic>
#include <cstdint>
#include <cstring>
#include <cwchar>
#include <cwctype>
#include <filesystem>
#include <iomanip>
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
#pragma comment(lib, "setupapi.lib")

namespace
{
constexpr int DwmwaExtendedFrameBounds = 9;
constexpr int DwmwaCloaked = 14;
constexpr UINT PwRenderFullContent = 0x00000002;
constexpr UINT_PTR EvaluationTimerId = 100;
constexpr UINT EvaluationTimerPeriodMs = 250;
constexpr UINT EvaluationIntervalMinMs = 10;
constexpr UINT EvaluationIntervalMaxMs = 2000;
constexpr int MinutesPerDay = 24 * 60;
constexpr UINT WmEvaluate = WM_APP + 1;
constexpr wchar_t OverlayWindowClassName[] = L"MonitorPrivacyGuard.Core.Overlay";
constexpr wchar_t EngineWindowClassName[] = L"MonitorPrivacyGuard.Core.Engine";
constexpr GUID MonitorInterfaceGuid{ 0xe6f07b5f, 0xee97, 0x4a90, { 0xb0, 0x76, 0x33, 0xf5, 0x7b, 0xf4, 0xea, 0xa7 } };

class UniqueHandle final
{
public:
    UniqueHandle() noexcept = default;

    explicit UniqueHandle(HANDLE handle) noexcept
        : m_handle(handle)
    {
    }

    ~UniqueHandle() noexcept
    {
        Reset();
    }

    UniqueHandle(const UniqueHandle&) = delete;
    UniqueHandle& operator=(const UniqueHandle&) = delete;

    UniqueHandle(UniqueHandle&& other) noexcept
        : m_handle(other.Release())
    {
    }

    UniqueHandle& operator=(UniqueHandle&& other) noexcept
    {
        if (this != &other)
        {
            Reset(other.Release());
        }

        return *this;
    }

    [[nodiscard]] HANDLE Get() const noexcept
    {
        return m_handle;
    }

    [[nodiscard]] bool IsValid() const noexcept
    {
        return m_handle != nullptr && m_handle != INVALID_HANDLE_VALUE;
    }

    [[nodiscard]] HANDLE* Put() noexcept
    {
        Reset();
        return &m_handle;
    }

    [[nodiscard]] HANDLE Release() noexcept
    {
        HANDLE handle = m_handle;
        m_handle = nullptr;
        return handle;
    }

    void Reset(HANDLE handle = nullptr) noexcept
    {
        if (IsValid())
        {
            CloseHandle(m_handle);
        }

        m_handle = handle;
    }

private:
    HANDLE m_handle{};
};

class UniqueRegKey final
{
public:
    UniqueRegKey() noexcept = default;

    explicit UniqueRegKey(HKEY key) noexcept
        : m_key(key)
    {
    }

    ~UniqueRegKey() noexcept
    {
        Reset();
    }

    UniqueRegKey(const UniqueRegKey&) = delete;
    UniqueRegKey& operator=(const UniqueRegKey&) = delete;

    UniqueRegKey(UniqueRegKey&& other) noexcept
        : m_key(other.Release())
    {
    }

    UniqueRegKey& operator=(UniqueRegKey&& other) noexcept
    {
        if (this != &other)
        {
            Reset(other.Release());
        }

        return *this;
    }

    [[nodiscard]] HKEY Get() const noexcept
    {
        return m_key;
    }

    [[nodiscard]] bool IsValid() const noexcept
    {
        return m_key != nullptr;
    }

    [[nodiscard]] HKEY* Put() noexcept
    {
        Reset();
        return &m_key;
    }

    [[nodiscard]] HKEY Release() noexcept
    {
        HKEY key = m_key;
        m_key = nullptr;
        return key;
    }

    void Reset(HKEY key = nullptr) noexcept
    {
        if (IsValid())
        {
            RegCloseKey(m_key);
        }

        m_key = key;
    }

private:
    HKEY m_key{};
};

class UniqueDevInfo final
{
public:
    UniqueDevInfo() noexcept = default;

    explicit UniqueDevInfo(HDEVINFO handle) noexcept
        : m_handle(handle)
    {
    }

    ~UniqueDevInfo() noexcept
    {
        Reset();
    }

    UniqueDevInfo(const UniqueDevInfo&) = delete;
    UniqueDevInfo& operator=(const UniqueDevInfo&) = delete;

    UniqueDevInfo(UniqueDevInfo&& other) noexcept
        : m_handle(other.Release())
    {
    }

    UniqueDevInfo& operator=(UniqueDevInfo&& other) noexcept
    {
        if (this != &other)
        {
            Reset(other.Release());
        }

        return *this;
    }

    [[nodiscard]] HDEVINFO Get() const noexcept
    {
        return m_handle;
    }

    [[nodiscard]] bool IsValid() const noexcept
    {
        return m_handle != nullptr && m_handle != INVALID_HANDLE_VALUE;
    }

    [[nodiscard]] HDEVINFO Release() noexcept
    {
        HDEVINFO handle = m_handle;
        m_handle = nullptr;
        return handle;
    }

    void Reset(HDEVINFO handle = nullptr) noexcept
    {
        if (IsValid())
        {
            SetupDiDestroyDeviceInfoList(m_handle);
        }

        m_handle = handle;
    }

private:
    HDEVINFO m_handle{ INVALID_HANDLE_VALUE };
};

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

enum class IntegrityFilter
{
    All = 0,
    MediumOrLower = 1,
    HighOrHigher = 2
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

struct RuleCondition
{
    bool IsEnabled{};
    int MinMonitorCount{};
    int MaxMonitorCount{};
    bool RequireDuplicateDisplay{};
    bool RequireTargetMonitorDuplicated{};
    bool UseTimeRange{};
    int StartMinuteOfDay{};
    int EndMinuteOfDay{};
};

struct AppRule
{
    std::wstring RuleId{};
    std::wstring DisplayName{};
    std::wstring ExecutablePath{};
    ListMode RuleListMode{ ListMode::Blacklist };
    std::set<std::wstring> TargetMonitors{};
    EffectType RuleEffectType{ EffectType::SolidFill };
    EffectParameters Effect{};
    bool IsEnabled{ true };
    RuleCondition ActivationCondition{};
    RuleCondition DeactivationCondition{};
};

struct MonitorDescriptor
{
    std::wstring MonitorId{};
    std::wstring DeviceName{};
    std::wstring WindowsDisplayNumber{};
    std::wstring RawDeviceName{};
    std::wstring DeviceInterfaceName{};
    std::wstring DeviceInstanceId{};
    std::wstring EdidSerial{};
    std::vector<std::wstring> DuplicateTargetIdentifiers{};
    NativeRect Bounds{};
    NativeRect WorkArea{};
    bool IsPrimary{};
    bool IsConnected{};
    bool IsDuplicateSource{};
    int TopologyGeneration{};
};

struct MonitorIdentity
{
    std::wstring DeviceInterfaceName{};
    std::wstring DeviceInstanceId{};
    std::wstring EdidSerial{};
    std::wstring FriendlyName{};
    bool IsPresent{};
};

struct ActiveDisplaySource
{
    MonitorIdentity PreferredIdentity{};
    std::vector<MonitorIdentity> TargetIdentities{};
    int TargetCount{};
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
    std::vector<std::wstring> IntersectingMonitors{};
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

[[nodiscard]] std::wstring TrimAsciiWhitespace(std::wstring value)
{
    const auto isWhitespace = [](wchar_t character) noexcept {
        return character == L' ' || character == L'\t' || character == L'\r' || character == L'\n';
        };

    while (!value.empty() && isWhitespace(value.front()))
    {
        value.erase(value.begin());
    }

    while (!value.empty() && isWhitespace(value.back()))
    {
        value.pop_back();
    }

    return value;
}

[[nodiscard]] std::wstring NormalizeIdentifier(std::wstring_view value)
{
    return ToLower(TrimAsciiWhitespace(std::wstring{ value }));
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
    catch (const std::filesystem::filesystem_error&)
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

    const auto appendControlEscape = [&escaped](wchar_t character) {
        const unsigned int code = static_cast<unsigned int>(character);
        const auto toHexDigit = [](unsigned int hex) {
            return static_cast<wchar_t>(hex < 10 ? (L'0' + hex) : (L'A' + (hex - 10)));
            };

        escaped += L"\\u00";
        escaped.push_back(toHexDigit((code >> 4) & 0x0F));
        escaped.push_back(toHexDigit(code & 0x0F));
        };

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
            if (character < 0x20)
            {
                appendControlEscape(character);
            }
            else
            {
                escaped += character;
            }
            break;
        }
    }

    return escaped;
}

void AppendJsonString(std::wstringstream& stream, std::wstring_view value)
{
    stream << L'"' << JsonEscape(value) << L'"';
}

void AppendJsonStringArray(std::wstringstream& stream, const std::vector<std::wstring>& values)
{
    stream << L'[';
    for (size_t index = 0; index < values.size(); ++index)
    {
        if (index > 0)
        {
            stream << L',';
        }

        AppendJsonString(stream, values[index]);
    }
    stream << L']';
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
    catch (const std::invalid_argument&)
    {
        return RGB(16, 16, 16);
    }
    catch (const std::out_of_range&)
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

[[nodiscard]] std::wstring ReadDeviceInstanceId(HDEVINFO deviceInfo, SP_DEVINFO_DATA& deviceInfoData)
{
    DWORD requiredCharacters = 0;
    if (SetupDiGetDeviceInstanceIdW(deviceInfo, &deviceInfoData, nullptr, 0, &requiredCharacters) || GetLastError() != ERROR_INSUFFICIENT_BUFFER)
    {
        return {};
    }

    std::wstring instanceId(requiredCharacters, L'\0');
    if (!SetupDiGetDeviceInstanceIdW(deviceInfo, &deviceInfoData, instanceId.data(), requiredCharacters, nullptr))
    {
        return {};
    }

    instanceId.resize(std::wcslen(instanceId.c_str()));
    return instanceId;
}

[[nodiscard]] std::wstring ReadDeviceRegistryStringProperty(HDEVINFO deviceInfo, SP_DEVINFO_DATA& deviceInfoData, DWORD property)
{
    DWORD dataType = 0;
    DWORD requiredBytes = 0;
    if (SetupDiGetDeviceRegistryPropertyW(deviceInfo, &deviceInfoData, property, &dataType, nullptr, 0, &requiredBytes) ||
        GetLastError() != ERROR_INSUFFICIENT_BUFFER ||
        dataType != REG_SZ ||
        requiredBytes == 0)
    {
        return {};
    }

    std::vector<wchar_t> buffer((requiredBytes / sizeof(wchar_t)) + 1, L'\0');
    if (!SetupDiGetDeviceRegistryPropertyW(deviceInfo, &deviceInfoData, property, &dataType, reinterpret_cast<PBYTE>(buffer.data()), requiredBytes, nullptr))
    {
        return {};
    }

    return std::wstring{ buffer.data() };
}

[[nodiscard]] std::wstring ParseEdidSerial(const std::vector<unsigned char>& edid)
{
    if (edid.size() < 128)
    {
        return {};
    }

    for (size_t offset = 54; offset + 18 <= edid.size() && offset < 126; offset += 18)
    {
        if (edid[offset] != 0x00 || edid[offset + 1] != 0x00 || edid[offset + 2] != 0x00 || edid[offset + 3] != 0xFF)
        {
            continue;
        }

        std::wstring descriptorSerial;
        for (size_t characterIndex = offset + 5; characterIndex < offset + 18; ++characterIndex)
        {
            const unsigned char character = edid[characterIndex];
            if (character == 0x00 || character == 0x0A || character == 0x0D)
            {
                break;
            }

            if (character >= 0x20 && character <= 0x7E)
            {
                descriptorSerial.push_back(static_cast<wchar_t>(character));
            }
        }

        descriptorSerial = TrimAsciiWhitespace(std::move(descriptorSerial));
        if (!descriptorSerial.empty())
        {
            return descriptorSerial;
        }
    }

    const auto numericSerial =
        static_cast<unsigned int>(edid[12]) |
        (static_cast<unsigned int>(edid[13]) << 8) |
        (static_cast<unsigned int>(edid[14]) << 16) |
        (static_cast<unsigned int>(edid[15]) << 24);
    if (numericSerial == 0 || numericSerial == 0xFFFFFFFF)
    {
        return {};
    }

    std::wstringstream stream;
    stream << std::uppercase << std::hex << std::setw(8) << std::setfill(L'0') << numericSerial;
    return stream.str();
}

[[nodiscard]] std::wstring ReadEdidSerial(std::wstring_view deviceInstanceId)
{
    if (deviceInstanceId.empty())
    {
        return {};
    }

    const std::wstring keyPath = L"SYSTEM\\CurrentControlSet\\Enum\\" + std::wstring{ deviceInstanceId } + L"\\Device Parameters";
    UniqueRegKey key;
    if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, keyPath.c_str(), 0, KEY_READ, key.Put()) != ERROR_SUCCESS)
    {
        return {};
    }

    DWORD dataType = 0;
    DWORD requiredBytes = 0;
    if (RegQueryValueExW(key.Get(), L"EDID", nullptr, &dataType, nullptr, &requiredBytes) != ERROR_SUCCESS ||
        dataType != REG_BINARY ||
        requiredBytes == 0)
    {
        return {};
    }

    std::vector<unsigned char> edid(requiredBytes);
    if (RegQueryValueExW(key.Get(), L"EDID", nullptr, &dataType, edid.data(), &requiredBytes) != ERROR_SUCCESS)
    {
        return {};
    }

    return ParseEdidSerial(edid);
}

[[nodiscard]] std::wstring ReadRegistryStringValue(HKEY key, const wchar_t* valueName)
{
    DWORD dataType = 0;
    DWORD requiredBytes = 0;
    if (RegQueryValueExW(key, valueName, nullptr, &dataType, nullptr, &requiredBytes) != ERROR_SUCCESS ||
        (dataType != REG_SZ && dataType != REG_EXPAND_SZ) ||
        requiredBytes == 0)
    {
        return {};
    }

    std::vector<wchar_t> buffer((requiredBytes / sizeof(wchar_t)) + 1, L'\0');
    if (RegQueryValueExW(key, valueName, nullptr, &dataType, reinterpret_cast<LPBYTE>(buffer.data()), &requiredBytes) != ERROR_SUCCESS)
    {
        return {};
    }

    std::wstring value{ buffer.data() };
    const size_t descriptionSeparator = value.find(L';');
    if (descriptionSeparator != std::wstring::npos && descriptionSeparator + 1 < value.size())
    {
        value = value.substr(descriptionSeparator + 1);
    }

    return TrimAsciiWhitespace(std::move(value));
}

[[nodiscard]] std::vector<std::wstring> EnumerateRegistrySubKeys(HKEY key)
{
    std::vector<std::wstring> subKeys;
    for (DWORD index = 0;; ++index)
    {
        std::wstring name(512, L'\0');
        DWORD nameLength = static_cast<DWORD>(name.size());
        const LSTATUS status = RegEnumKeyExW(key, index, name.data(), &nameLength, nullptr, nullptr, nullptr, nullptr);
        if (status == ERROR_NO_MORE_ITEMS)
        {
            break;
        }

        if (status != ERROR_SUCCESS)
        {
            continue;
        }

        name.resize(nameLength);
        if (!name.empty())
        {
            subKeys.push_back(std::move(name));
        }
    }

    return subKeys;
}

[[nodiscard]] std::vector<MonitorIdentity> EnumerateRegistryMonitorIdentities()
{
    UniqueRegKey displayRoot;
    if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, L"SYSTEM\\CurrentControlSet\\Enum\\DISPLAY", 0, KEY_READ, displayRoot.Put()) != ERROR_SUCCESS)
    {
        return {};
    }

    std::vector<MonitorIdentity> identities;
    for (const std::wstring& hardwareId : EnumerateRegistrySubKeys(displayRoot.Get()))
    {
        UniqueRegKey hardwareKey;
        if (RegOpenKeyExW(displayRoot.Get(), hardwareId.c_str(), 0, KEY_READ, hardwareKey.Put()) != ERROR_SUCCESS)
        {
            continue;
        }

        for (const std::wstring& instanceIdPart : EnumerateRegistrySubKeys(hardwareKey.Get()))
        {
            UniqueRegKey instanceKey;
            if (RegOpenKeyExW(hardwareKey.Get(), instanceIdPart.c_str(), 0, KEY_READ, instanceKey.Put()) != ERROR_SUCCESS)
            {
                continue;
            }

            MonitorIdentity identity;
            identity.DeviceInstanceId = L"DISPLAY\\" + hardwareId + L"\\" + instanceIdPart;
            identity.EdidSerial = ReadEdidSerial(identity.DeviceInstanceId);
            identity.FriendlyName = ReadRegistryStringValue(instanceKey.Get(), L"FriendlyName");
            if (identity.FriendlyName.empty())
            {
                identity.FriendlyName = ReadRegistryStringValue(instanceKey.Get(), L"DeviceDesc");
            }

            identities.push_back(std::move(identity));
        }
    }

    return identities;
}

[[nodiscard]] std::vector<MonitorIdentity> EnumerateMonitorDeviceInterfaces(DWORD flags)
{
    UniqueDevInfo deviceInfo{ SetupDiGetClassDevsW(&MonitorInterfaceGuid, nullptr, nullptr, DIGCF_DEVICEINTERFACE | flags) };
    if (!deviceInfo.IsValid())
    {
        return {};
    }

    std::vector<MonitorIdentity> identities;
    for (DWORD index = 0;; ++index)
    {
        SP_DEVICE_INTERFACE_DATA interfaceData{};
        interfaceData.cbSize = sizeof(interfaceData);
        if (!SetupDiEnumDeviceInterfaces(deviceInfo.Get(), nullptr, &MonitorInterfaceGuid, index, &interfaceData))
        {
            break;
        }

        DWORD requiredBytes = 0;
        SetupDiGetDeviceInterfaceDetailW(deviceInfo.Get(), &interfaceData, nullptr, 0, &requiredBytes, nullptr);
        if (requiredBytes == 0)
        {
            continue;
        }

        std::vector<unsigned char> detailBuffer(requiredBytes);
        auto* detailData = reinterpret_cast<SP_DEVICE_INTERFACE_DETAIL_DATA_W*>(detailBuffer.data());
        detailData->cbSize = sizeof(SP_DEVICE_INTERFACE_DETAIL_DATA_W);

        SP_DEVINFO_DATA deviceInfoData{};
        deviceInfoData.cbSize = sizeof(deviceInfoData);
        if (!SetupDiGetDeviceInterfaceDetailW(deviceInfo.Get(), &interfaceData, detailData, requiredBytes, nullptr, &deviceInfoData))
        {
            continue;
        }

        MonitorIdentity identity;
        identity.DeviceInterfaceName = detailData->DevicePath;
        identity.DeviceInstanceId = ReadDeviceInstanceId(deviceInfo.Get(), deviceInfoData);
        identity.EdidSerial = ReadEdidSerial(identity.DeviceInstanceId);
        identity.FriendlyName = ReadDeviceRegistryStringProperty(deviceInfo.Get(), deviceInfoData, SPDRP_FRIENDLYNAME);
        if (identity.FriendlyName.empty())
        {
            identity.FriendlyName = ReadDeviceRegistryStringProperty(deviceInfo.Get(), deviceInfoData, SPDRP_DEVICEDESC);
        }
        identity.IsPresent = (flags & DIGCF_PRESENT) != 0;
        identities.push_back(std::move(identity));
    }

    return identities;
}

void FillMissingMonitorIdentity(MonitorIdentity& destination, const MonitorIdentity& source);

[[nodiscard]] std::vector<MonitorIdentity> EnumerateMonitorIdentities()
{
    std::vector<MonitorIdentity> identities = EnumerateMonitorDeviceInterfaces(0);
    const std::vector<MonitorIdentity> presentIdentities = EnumerateMonitorDeviceInterfaces(DIGCF_PRESENT);

    std::set<std::wstring> presentInterfaceNames;
    for (const MonitorIdentity& identity : presentIdentities)
    {
        if (!identity.DeviceInterfaceName.empty())
        {
            presentInterfaceNames.insert(NormalizeIdentifier(identity.DeviceInterfaceName));
        }
    }

    for (MonitorIdentity& identity : identities)
    {
        identity.IsPresent = presentInterfaceNames.contains(NormalizeIdentifier(identity.DeviceInterfaceName));
    }

    std::unordered_map<std::wstring, size_t> identityIndexesByInstanceId;
    for (size_t index = 0; index < identities.size(); ++index)
    {
        const std::wstring instanceKey = NormalizeIdentifier(identities[index].DeviceInstanceId);
        if (!instanceKey.empty())
        {
            identityIndexesByInstanceId[instanceKey] = index;
        }
    }

    for (const MonitorIdentity& registryIdentity : EnumerateRegistryMonitorIdentities())
    {
        const std::wstring instanceKey = NormalizeIdentifier(registryIdentity.DeviceInstanceId);
        if (instanceKey.empty())
        {
            continue;
        }

        const auto existingIdentity = identityIndexesByInstanceId.find(instanceKey);
        if (existingIdentity == identityIndexesByInstanceId.end())
        {
            identityIndexesByInstanceId[instanceKey] = identities.size();
            identities.push_back(registryIdentity);
            continue;
        }

        FillMissingMonitorIdentity(identities[existingIdentity->second], registryIdentity);
    }

    return identities;
}

void FillMissingMonitorIdentity(MonitorIdentity& destination, const MonitorIdentity& source);

[[nodiscard]] std::unordered_map<std::wstring, ActiveDisplaySource> EnumerateActiveDisplaySources()
{
    std::unordered_map<std::wstring, ActiveDisplaySource> sourcesByGdiDeviceName;

    UINT32 pathCount = 0;
    UINT32 modeCount = 0;
    LONG result = GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, &pathCount, &modeCount);
    if (result != ERROR_SUCCESS)
    {
        return sourcesByGdiDeviceName;
    }

    for (int attempt = 0; attempt < 3; ++attempt)
    {
        std::vector<DISPLAYCONFIG_PATH_INFO> paths(pathCount);
        std::vector<DISPLAYCONFIG_MODE_INFO> modes(modeCount);
        result = QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, &pathCount, paths.data(), &modeCount, modes.data(), nullptr);
        if (result == ERROR_INSUFFICIENT_BUFFER)
        {
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, &pathCount, &modeCount) != ERROR_SUCCESS)
            {
                return sourcesByGdiDeviceName;
            }

            continue;
        }

        if (result != ERROR_SUCCESS)
        {
            return sourcesByGdiDeviceName;
        }

        paths.resize(pathCount);
        for (const DISPLAYCONFIG_PATH_INFO& path : paths)
        {
            DISPLAYCONFIG_SOURCE_DEVICE_NAME sourceName{};
            sourceName.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
            sourceName.header.size = sizeof(sourceName);
            sourceName.header.adapterId = path.sourceInfo.adapterId;
            sourceName.header.id = path.sourceInfo.id;
            if (DisplayConfigGetDeviceInfo(&sourceName.header) != ERROR_SUCCESS)
            {
                continue;
            }

            MonitorIdentity identity;
            DISPLAYCONFIG_TARGET_DEVICE_NAME targetName{};
            targetName.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME;
            targetName.header.size = sizeof(targetName);
            targetName.header.adapterId = path.targetInfo.adapterId;
            targetName.header.id = path.targetInfo.id;
            if (DisplayConfigGetDeviceInfo(&targetName.header) == ERROR_SUCCESS)
            {
                identity.DeviceInterfaceName = targetName.monitorDevicePath;
                identity.FriendlyName = targetName.monitorFriendlyDeviceName;
            }
            identity.IsPresent = true;

            ActiveDisplaySource& source = sourcesByGdiDeviceName[NormalizeIdentifier(sourceName.viewGdiDeviceName)];
            source.TargetCount++;
            source.TargetIdentities.push_back(identity);
            FillMissingMonitorIdentity(source.PreferredIdentity, identity);
        }

        return sourcesByGdiDeviceName;
    }

    return sourcesByGdiDeviceName;
}

void FillMissingMonitorIdentity(MonitorIdentity& destination, const MonitorIdentity& source)
{
    if (destination.DeviceInterfaceName.empty())
    {
        destination.DeviceInterfaceName = source.DeviceInterfaceName;
    }

    if (destination.DeviceInstanceId.empty())
    {
        destination.DeviceInstanceId = source.DeviceInstanceId;
    }

    if (destination.EdidSerial.empty())
    {
        destination.EdidSerial = source.EdidSerial;
    }

    if (destination.FriendlyName.empty())
    {
        destination.FriendlyName = source.FriendlyName;
    }

    destination.IsPresent = destination.IsPresent || source.IsPresent;
}

[[nodiscard]] std::wstring BuildStableMonitorId(const MonitorIdentity& identity, std::wstring_view windowsDisplayNumber, std::wstring_view rawDeviceName)
{
    if (!identity.DeviceInstanceId.empty())
    {
        return L"device-instance:" + identity.DeviceInstanceId;
    }

    if (!identity.DeviceInterfaceName.empty())
    {
        return L"device-interface:" + identity.DeviceInterfaceName;
    }

    if (!identity.EdidSerial.empty())
    {
        return L"edid-serial:" + identity.EdidSerial;
    }

    if (!windowsDisplayNumber.empty())
    {
        return L"display-number:" + std::wstring{ windowsDisplayNumber };
    }

    return std::wstring{ rawDeviceName };
}

[[nodiscard]] std::wstring BuildMonitorDeviceName(const MonitorIdentity& identity, std::wstring_view windowsDisplayNumber)
{
    if (!identity.FriendlyName.empty())
    {
        return identity.FriendlyName;
    }

    if (!windowsDisplayNumber.empty())
    {
        return std::wstring{ windowsDisplayNumber };
    }

    if (!identity.EdidSerial.empty())
    {
        return L"EDID " + identity.EdidSerial;
    }

    if (!identity.DeviceInstanceId.empty())
    {
        return identity.DeviceInstanceId;
    }

    return identity.DeviceInterfaceName;
}

[[nodiscard]] bool IsDefaultMonitorInstance(std::wstring_view deviceInstanceId)
{
    return NormalizeIdentifier(deviceInstanceId).starts_with(L"display\\default_monitor\\");
}

[[nodiscard]] bool HasUsableDisconnectedMonitorIdentity(const MonitorIdentity& identity)
{
    if (identity.DeviceInstanceId.empty() && identity.DeviceInterfaceName.empty() && identity.EdidSerial.empty())
    {
        return false;
    }

    // DEFAULT_MONITOR entries are Windows fallback devices, not durable physical monitor identities.
    return !IsDefaultMonitorInstance(identity.DeviceInstanceId);
}

void AddMonitorIdentifier(std::set<std::wstring>& identifiers, std::wstring_view value)
{
    const std::wstring normalized = NormalizeIdentifier(value);
    if (!normalized.empty())
    {
        identifiers.insert(normalized);
    }
}

void AddMonitorIdentifier(std::vector<std::wstring>& identifiers, std::wstring_view value)
{
    const std::wstring normalized = NormalizeIdentifier(value);
    if (!normalized.empty() && std::ranges::find(identifiers, normalized) == identifiers.end())
    {
        identifiers.push_back(normalized);
    }
}

[[nodiscard]] std::set<std::wstring> GetMonitorIdentifiers(const MonitorDescriptor& screen)
{
    std::set<std::wstring> identifiers;
    AddMonitorIdentifier(identifiers, screen.MonitorId);
    AddMonitorIdentifier(identifiers, screen.WindowsDisplayNumber);
    AddMonitorIdentifier(identifiers, screen.RawDeviceName);
    AddMonitorIdentifier(identifiers, screen.DeviceInterfaceName);
    AddMonitorIdentifier(identifiers, screen.DeviceInstanceId);
    AddMonitorIdentifier(identifiers, screen.EdidSerial);
    for (const std::wstring& duplicateTargetIdentifier : screen.DuplicateTargetIdentifiers)
    {
        AddMonitorIdentifier(identifiers, duplicateTargetIdentifier);
    }
    return identifiers;
}

[[nodiscard]] bool MatchesMonitorSelection(const AppRule& rule, const MonitorDescriptor& screen)
{
    const std::set<std::wstring> identifiers = GetMonitorIdentifiers(screen);
    for (const std::wstring& identifier : identifiers)
    {
        if (rule.TargetMonitors.contains(identifier))
        {
            return true;
        }
    }

    return false;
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
    UniqueHandle process{ OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, processId) };
    if (!process.IsValid())
    {
        return {};
    }

    std::wstring path(32768, L'\0');
    DWORD size = static_cast<DWORD>(path.size());
    const BOOL result = QueryFullProcessImageNameW(process.Get(), 0, path.data(), &size);

    if (!result || size == 0)
    {
        return {};
    }

    path.resize(size);
    return path;
}

[[nodiscard]] std::optional<DWORD> GetProcessIntegrityRid(DWORD processId)
{
    UniqueHandle process{ OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, processId) };
    if (!process.IsValid())
    {
        return std::nullopt;
    }

    UniqueHandle token;
    if (!OpenProcessToken(process.Get(), TOKEN_QUERY, token.Put()))
    {
        return std::nullopt;
    }

    DWORD requiredBytes = 0;
    if (GetTokenInformation(token.Get(), TokenIntegrityLevel, nullptr, 0, &requiredBytes) || GetLastError() != ERROR_INSUFFICIENT_BUFFER)
    {
        return std::nullopt;
    }

    std::vector<BYTE> buffer(requiredBytes);
    if (!GetTokenInformation(token.Get(), TokenIntegrityLevel, buffer.data(), requiredBytes, &requiredBytes))
    {
        return std::nullopt;
    }

    const auto* mandatoryLabel = reinterpret_cast<const TOKEN_MANDATORY_LABEL*>(buffer.data());
    if (mandatoryLabel->Label.Sid == nullptr || !IsValidSid(mandatoryLabel->Label.Sid))
    {
        return std::nullopt;
    }

    const UCHAR subAuthorityCount = *GetSidSubAuthorityCount(mandatoryLabel->Label.Sid);
    if (subAuthorityCount == 0)
    {
        return std::nullopt;
    }

    const DWORD rid = *GetSidSubAuthority(mandatoryLabel->Label.Sid, static_cast<DWORD>(subAuthorityCount - 1));
    return rid;
}

[[nodiscard]] bool MatchesIntegrityFilter(DWORD processId, IntegrityFilter filter)
{
    if (filter == IntegrityFilter::All)
    {
        return true;
    }

    const std::optional<DWORD> integrityRid = GetProcessIntegrityRid(processId);
    if (!integrityRid.has_value())
    {
        return filter == IntegrityFilter::MediumOrLower;
    }

    const bool isHighOrHigher = integrityRid.value() >= SECURITY_MANDATORY_HIGH_RID;
    return filter == IntegrityFilter::HighOrHigher ? isHighOrHigher : !isHighOrHigher;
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
    catch (const std::filesystem::filesystem_error&)
    {
        return {};
    }
}

struct ChildProcessSearchContext
{
    DWORD HostProcessId{};
    std::wstring ExecutablePath{};
};

BOOL CALLBACK ChildProcessEnumCallback(HWND hwnd, LPARAM lParam)
{
    auto* context = reinterpret_cast<ChildProcessSearchContext*>(lParam);
    if (context == nullptr || hwnd == nullptr)
    {
        return TRUE;
    }

    DWORD processId = 0;
    GetWindowThreadProcessId(hwnd, &processId);
    if (processId == 0 || processId == context->HostProcessId || processId == GetCurrentProcessId())
    {
        return TRUE;
    }

    std::wstring executablePath = GetProcessImagePath(processId);
    if (executablePath.empty())
    {
        return TRUE;
    }

    context->ExecutablePath = std::move(executablePath);
    return FALSE;
}

[[nodiscard]] bool IsApplicationFrameHostPath(std::wstring_view executablePath)
{
    return ToLower(GetFileStem(executablePath)) == L"applicationframehost";
}

[[nodiscard]] std::wstring GetHostedChildProcessImagePath(HWND hwnd, DWORD hostProcessId)
{
    ChildProcessSearchContext context{ hostProcessId, {} };
    EnumChildWindows(hwnd, ChildProcessEnumCallback, reinterpret_cast<LPARAM>(&context));
    return context.ExecutablePath;
}

[[nodiscard]] std::wstring ResolveWindowExecutablePath(HWND hwnd, DWORD processId)
{
    std::wstring executablePath = GetProcessImagePath(processId);
    if (IsApplicationFrameHostPath(executablePath))
    {
        std::wstring hostedPath = GetHostedChildProcessImagePath(hwnd, processId);
        if (!hostedPath.empty())
        {
            return hostedPath;
        }
    }

    return executablePath;
}

[[nodiscard]] std::wstring FormatRect(const NativeRect& rect)
{
    std::wstringstream stream;
    stream << rect.Left << L',' << rect.Top << L' ' << rect.Width() << L'x' << rect.Height();
    return stream.str();
}

#ifdef _DEBUG
[[nodiscard]] std::wstring FormatHwnd(HWND hwnd)
{
    if (hwnd == nullptr)
    {
        return L"null";
    }

    std::wstringstream stream;
    stream << L"0x" << std::hex << reinterpret_cast<std::uintptr_t>(hwnd);
    return stream.str();
}

[[nodiscard]] std::wstring FormatInsertAfterHwnd(HWND hwnd)
{
    if (hwnd == HWND_TOP)
    {
        return L"HWND_TOP";
    }

    if (hwnd == HWND_BOTTOM)
    {
        return L"HWND_BOTTOM";
    }

    if (hwnd == HWND_TOPMOST)
    {
        return L"HWND_TOPMOST";
    }

    if (hwnd == HWND_NOTOPMOST)
    {
        return L"HWND_NOTOPMOST";
    }

    return FormatHwnd(hwnd);
}

[[nodiscard]] std::wstring FormatHex(ULONG_PTR value)
{
    std::wstringstream stream;
    stream << L"0x" << std::hex << value;
    return stream.str();
}

[[nodiscard]] std::wstring GetWindowClassName(HWND hwnd)
{
    wchar_t className[256]{};
    if (hwnd == nullptr || !IsWindow(hwnd) || GetClassNameW(hwnd, className, static_cast<int>(_countof(className))) <= 0)
    {
        return {};
    }

    return className;
}

[[nodiscard]] std::wstring FormatWindowBand(HWND hwnd)
{
    using GetWindowBandProc = BOOL(WINAPI*)(HWND, DWORD*);

    HMODULE user32 = GetModuleHandleW(L"user32.dll");
    if (user32 == nullptr)
    {
        return L"unavailable:user32";
    }

    const auto getWindowBand = reinterpret_cast<GetWindowBandProc>(GetProcAddress(user32, "GetWindowBand"));
    if (getWindowBand == nullptr)
    {
        return L"unavailable:proc";
    }

    DWORD band = 0;
    SetLastError(ERROR_SUCCESS);
    if (!getWindowBand(hwnd, &band))
    {
        const DWORD error = GetLastError();
        std::wstringstream stream;
        stream << L"failed:" << error;
        return stream.str();
    }

    std::wstringstream stream;
    stream << band;
    return stream.str();
}

[[nodiscard]] std::wstring FormatIntegrityRid(DWORD rid)
{
    if (rid < SECURITY_MANDATORY_LOW_RID)
    {
        return L"Untrusted";
    }

    if (rid < SECURITY_MANDATORY_MEDIUM_RID)
    {
        return L"Low";
    }

    if (rid < SECURITY_MANDATORY_HIGH_RID)
    {
        return rid == SECURITY_MANDATORY_MEDIUM_RID ? L"Medium" : L"MediumPlus";
    }

    if (rid < SECURITY_MANDATORY_SYSTEM_RID)
    {
        return L"High";
    }

    if (rid < SECURITY_MANDATORY_PROTECTED_PROCESS_RID)
    {
        return L"System";
    }

    return L"Protected";
}

[[nodiscard]] std::wstring FormatElevationType(TOKEN_ELEVATION_TYPE elevationType)
{
    switch (elevationType)
    {
    case TokenElevationTypeDefault:
        return L"Default";
    case TokenElevationTypeFull:
        return L"Full";
    case TokenElevationTypeLimited:
        return L"Limited";
    default:
        return L"Unknown";
    }
}

[[nodiscard]] std::wstring FormatProcessSecurityDiagnostics(DWORD processId)
{
    UniqueHandle process{ OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, processId) };
    if (!process.IsValid())
    {
        std::wstringstream stream;
        stream << L"pid=" << processId << L" openProcessError=" << GetLastError();
        return stream.str();
    }

    UniqueHandle token;
    if (!OpenProcessToken(process.Get(), TOKEN_QUERY, token.Put()))
    {
        const DWORD error = GetLastError();

        std::wstringstream stream;
        stream << L"pid=" << processId << L" openTokenError=" << error;
        return stream.str();
    }

    std::wstring integrity = L"unknown";
    DWORD integrityBytes = 0;
    if (!GetTokenInformation(token.Get(), TokenIntegrityLevel, nullptr, 0, &integrityBytes) && GetLastError() == ERROR_INSUFFICIENT_BUFFER)
    {
        std::vector<BYTE> buffer(integrityBytes);
        if (GetTokenInformation(token.Get(), TokenIntegrityLevel, buffer.data(), integrityBytes, &integrityBytes))
        {
            const auto* mandatoryLabel = reinterpret_cast<const TOKEN_MANDATORY_LABEL*>(buffer.data());
            if (mandatoryLabel->Label.Sid != nullptr && IsValidSid(mandatoryLabel->Label.Sid))
            {
                const UCHAR subAuthorityCount = *GetSidSubAuthorityCount(mandatoryLabel->Label.Sid);
                if (subAuthorityCount > 0)
                {
                    const DWORD rid = *GetSidSubAuthority(mandatoryLabel->Label.Sid, static_cast<DWORD>(subAuthorityCount - 1));
                    std::wstringstream integrityStream;
                    integrityStream << FormatIntegrityRid(rid) << L'(' << rid << L')';
                    integrity = integrityStream.str();
                }
            }
        }
        else
        {
            std::wstringstream integrityStream;
            integrityStream << L"failed:" << GetLastError();
            integrity = integrityStream.str();
        }
    }

    TOKEN_ELEVATION_TYPE elevationType{};
    DWORD elevationTypeBytes = 0;
    std::wstring elevation = L"unknown";
    if (GetTokenInformation(token.Get(), TokenElevationType, &elevationType, sizeof(elevationType), &elevationTypeBytes))
    {
        elevation = FormatElevationType(elevationType);
    }
    else
    {
        std::wstringstream elevationStream;
        elevationStream << L"failed:" << GetLastError();
        elevation = elevationStream.str();
    }

    TOKEN_ELEVATION tokenElevation{};
    DWORD elevationBytes = 0;
    std::wstring elevated = L"unknown";
    if (GetTokenInformation(token.Get(), TokenElevation, &tokenElevation, sizeof(tokenElevation), &elevationBytes))
    {
        elevated = tokenElevation.TokenIsElevated != 0 ? L"true" : L"false";
    }
    else
    {
        std::wstringstream elevatedStream;
        elevatedStream << L"failed:" << GetLastError();
        elevated = elevatedStream.str();
    }

    std::wstringstream stream;
    stream << L"pid=" << processId << L" integrity=" << integrity << L" elevationType=" << elevation << L" elevated=" << elevated;
    return stream.str();
}

[[nodiscard]] std::wstring FormatWindowDiagnostics(HWND hwnd)
{
    if (hwnd == nullptr)
    {
        return L"hwnd=null";
    }

    if (!IsWindow(hwnd))
    {
        std::wstringstream stream;
        stream << L"hwnd=" << FormatHwnd(hwnd) << L" valid=false";
        return stream.str();
    }

    DWORD processId = 0;
    const DWORD threadId = GetWindowThreadProcessId(hwnd, &processId);
    const LONG_PTR style = GetWindowLongPtrW(hwnd, GWL_STYLE);
    const LONG_PTR extendedStyle = GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
    const NativeRect bounds = GetWindowBounds(hwnd);

    std::wstringstream stream;
    stream << L"hwnd=" << FormatHwnd(hwnd)
        << L" pid=" << processId
        << L" tid=" << threadId
        << L" class=" << GetWindowClassName(hwnd)
        << L" title=" << GetWindowTitle(hwnd)
        << L" bounds=" << FormatRect(bounds)
        << L" style=" << FormatHex(static_cast<ULONG_PTR>(style))
        << L" exStyle=" << FormatHex(static_cast<ULONG_PTR>(extendedStyle))
        << L" visible=" << (IsWindowVisible(hwnd) ? L"true" : L"false")
        << L" iconic=" << (IsIconic(hwnd) ? L"true" : L"false")
        << L" cloaked=" << (IsCloaked(hwnd) ? L"true" : L"false")
        << L" topmost=" << ((extendedStyle & WS_EX_TOPMOST) != 0 ? L"true" : L"false")
        << L" band=" << FormatWindowBand(hwnd)
        << L" owner=" << FormatHwnd(GetWindow(hwnd, GW_OWNER))
        << L" root=" << FormatHwnd(GetAncestor(hwnd, GA_ROOT));
    return stream.str();
}
#endif

class LogSink final
{
public:
    void SetCallback(MpgLogCallback callback)
    {
        std::scoped_lock lock{ m_mutex };
        m_callback = callback;
    }

    void Write(LogLevel level, std::wstring_view module, std::wstring_view message, std::wstring_view ruleId = {}, HWND hwnd = nullptr, int processId = 0, std::wstring_view monitorId = {})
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
            const std::wstring monitorIdValue{ monitorId };
            callback(static_cast<int>(level), moduleValue.c_str(), messageValue.c_str(), ruleIdValue.c_str(), reinterpret_cast<long long>(hwnd), processId, monitorIdValue.c_str());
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

struct OverlayUpdate
{
    NativeRect Rect{};
    EffectType Type{ EffectType::SolidFill };
    EffectParameters Effect{};
    HWND ProtectedWindow{};
    UINT RedrawIntervalMs{ EvaluationTimerPeriodMs };
};

class OverlayWindow final
{
public:
    explicit OverlayWindow(const OverlayUpdate& update)
    {
        EnsureWindowClass();
        constexpr DWORD extendedStyle = WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT;
        m_hwnd = CreateWindowExW(extendedStyle, OverlayWindowClassName, L"Monitor Privacy Guard Overlay", WS_POPUP, update.Rect.Left, update.Rect.Top, update.Rect.Width(), update.Rect.Height(), update.ProtectedWindow, nullptr, GetModuleHandleW(nullptr), nullptr);
        if (m_hwnd == nullptr)
        {
            throw std::runtime_error{ "CreateWindowExW failed" };
        }

        Update(update);
    }

    OverlayWindow(const OverlayWindow&) = delete;
    OverlayWindow& operator=(const OverlayWindow&) = delete;

    ~OverlayWindow()
    {
        Destroy();
    }

    void Update(const OverlayUpdate& update)
    {
        const bool needsFullRedraw = ShouldRedraw(update);
        m_state = update;
        m_color = ParseColorRef(m_state.Effect.SolidColor);
        m_opacity = static_cast<BYTE>(std::clamp(m_state.Effect.Opacity, 0, 255));
        m_blurRadius = std::max(0, m_state.Effect.BlurRadius);

        const int width = m_state.Rect.Width();
        const int height = m_state.Rect.Height();
        if (width <= 0 || height <= 0)
        {
            Hide();
            return;
        }

        if (m_state.ProtectedWindow == nullptr || !IsWindow(m_state.ProtectedWindow))
        {
            Hide();
            return;
        }

        if (!needsFullRedraw)
        {
            Show();
            return;
        }

        std::vector<std::uint32_t> pixels;
        RenderPixels(width, height, pixels);
        ApplyLayeredPixels(width, height, pixels);
        m_lastRenderTick = GetTickCount64();
        Show();
    }

private:
    class GdiSurface final
    {
    public:
        GdiSurface() = default;
        GdiSurface(const GdiSurface&) = delete;
        GdiSurface& operator=(const GdiSurface&) = delete;

        ~GdiSurface()
        {
            Reset();
        }

        [[nodiscard]] bool Create(int width, int height)
        {
            Reset();
            if (width <= 0 || height <= 0)
            {
                return false;
            }

            m_screenDc = GetDC(nullptr);
            if (m_screenDc == nullptr)
            {
                return false;
            }

            m_memoryDc = CreateCompatibleDC(m_screenDc);
            if (m_memoryDc == nullptr)
            {
                Reset();
                return false;
            }

            BITMAPINFO bitmapInfo{};
            bitmapInfo.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
            bitmapInfo.bmiHeader.biWidth = width;
            bitmapInfo.bmiHeader.biHeight = -height;
            bitmapInfo.bmiHeader.biPlanes = 1;
            bitmapInfo.bmiHeader.biBitCount = 32;
            bitmapInfo.bmiHeader.biCompression = BI_RGB;

            void* bits = nullptr;
            m_bitmap = CreateDIBSection(m_screenDc, &bitmapInfo, DIB_RGB_COLORS, &bits, nullptr, 0);
            if (m_bitmap == nullptr || bits == nullptr)
            {
                Reset();
                return false;
            }

            m_previousBitmap = SelectObject(m_memoryDc, m_bitmap);
            if (m_previousBitmap == nullptr || m_previousBitmap == HGDI_ERROR)
            {
                Reset();
                return false;
            }

            m_bits = static_cast<std::uint32_t*>(bits);
            m_width = width;
            m_height = height;
            return true;
        }

        void Reset() noexcept
        {
            if (m_memoryDc != nullptr && m_previousBitmap != nullptr && m_previousBitmap != HGDI_ERROR)
            {
                SelectObject(m_memoryDc, m_previousBitmap);
            }

            if (m_bitmap != nullptr)
            {
                DeleteObject(m_bitmap);
            }

            if (m_memoryDc != nullptr)
            {
                DeleteDC(m_memoryDc);
            }

            if (m_screenDc != nullptr)
            {
                ReleaseDC(nullptr, m_screenDc);
            }

            m_screenDc = nullptr;
            m_memoryDc = nullptr;
            m_bitmap = nullptr;
            m_previousBitmap = nullptr;
            m_bits = nullptr;
            m_width = 0;
            m_height = 0;
        }

        [[nodiscard]] HDC ScreenDc() const noexcept
        {
            return m_screenDc;
        }

        [[nodiscard]] HDC MemoryDc() const noexcept
        {
            return m_memoryDc;
        }

        [[nodiscard]] std::uint32_t* Bits() const noexcept
        {
            return m_bits;
        }

        [[nodiscard]] int Width() const noexcept
        {
            return m_width;
        }

        [[nodiscard]] int Height() const noexcept
        {
            return m_height;
        }

    private:
        HDC m_screenDc{};
        HDC m_memoryDc{};
        HBITMAP m_bitmap{};
        HGDIOBJ m_previousBitmap{};
        std::uint32_t* m_bits{};
        int m_width{};
        int m_height{};
    };

    struct PseudoSourceWindow
    {
        HWND Hwnd{};
        NativeRect Bounds{};
    };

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
        if (message == WM_ERASEBKGND)
        {
            return 1;
        }

        return DefWindowProcW(hwnd, message, wParam, lParam);
    }

    [[nodiscard]] static NativeRect GetVirtualScreenBounds() noexcept
    {
        const int left = GetSystemMetrics(SM_XVIRTUALSCREEN);
        const int top = GetSystemMetrics(SM_YVIRTUALSCREEN);
        const int width = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        const int height = GetSystemMetrics(SM_CYVIRTUALSCREEN);
        return NativeRect{ left, top, left + width, top + height };
    }

    [[nodiscard]] static bool IsTopMostWindow(HWND hwnd) noexcept
    {
        if (hwnd == nullptr || !IsWindow(hwnd))
        {
            return false;
        }

        const LONG_PTR style = GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
        return (style & WS_EX_TOPMOST) != 0;
    }

    [[nodiscard]] static bool IsOwnedOverlayWindow(HWND hwnd) noexcept
    {
        if (hwnd == nullptr || !IsWindow(hwnd))
        {
            return false;
        }

        wchar_t className[128]{};
        return GetClassNameW(hwnd, className, 128) > 0 && std::wstring_view{ className } == OverlayWindowClassName;
    }

    [[nodiscard]] static bool IsOwnedByWindow(HWND hwnd, HWND ownerWindow) noexcept
    {
        if (hwnd == nullptr || ownerWindow == nullptr)
        {
            return false;
        }

        for (HWND owner = GetWindow(hwnd, GW_OWNER); owner != nullptr; owner = GetWindow(owner, GW_OWNER))
        {
            if (owner == ownerWindow)
            {
                return true;
            }
        }

        return false;
    }

    [[nodiscard]] static bool IsZOrderBarrierWindow(HWND hwnd, HWND overlayWindow, HWND protectedWindow, bool protectedTopMost) noexcept
    {
        if (hwnd == nullptr || hwnd == overlayWindow || !IsWindow(hwnd) || IsOwnedOverlayWindow(hwnd))
        {
            return false;
        }

        if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || IsCloaked(hwnd) || IsOwnedByWindow(hwnd, protectedWindow))
        {
            return false;
        }

        const NativeRect bounds = GetWindowBounds(hwnd);
        if (bounds.IsEmpty())
        {
            return false;
        }

        return IsTopMostWindow(hwnd) == protectedTopMost;
    }

    [[nodiscard]] static HWND FindInsertAfterForProtectedWindow(HWND overlayWindow, HWND protectedWindow, bool protectedTopMost) noexcept
    {
        if (protectedWindow == nullptr || !IsWindow(protectedWindow))
        {
            return protectedTopMost ? HWND_TOPMOST : HWND_TOP;
        }

        for (HWND candidate = GetWindow(protectedWindow, GW_HWNDPREV); candidate != nullptr; candidate = GetWindow(candidate, GW_HWNDPREV))
        {
            if (IsZOrderBarrierWindow(candidate, overlayWindow, protectedWindow, protectedTopMost))
            {
                return candidate;
            }
        }

        return protectedTopMost ? HWND_TOPMOST : HWND_TOP;
    }

    [[nodiscard]] static bool IsOverlayAboveProtectedWindow(HWND overlayWindow, HWND protectedWindow) noexcept
    {
        if (overlayWindow == nullptr || protectedWindow == nullptr || !IsWindow(overlayWindow) || !IsWindow(protectedWindow))
        {
            return false;
        }

        if (IsOwnedByWindow(overlayWindow, protectedWindow))
        {
            return true;
        }

        for (HWND candidate = GetWindow(protectedWindow, GW_HWNDPREV); candidate != nullptr; candidate = GetWindow(candidate, GW_HWNDPREV))
        {
            if (candidate == overlayWindow)
            {
                return true;
            }
        }

        return false;
    }

    [[nodiscard]] static std::uint32_t MakePixel(std::uint8_t blue, std::uint8_t green, std::uint8_t red, std::uint8_t alpha) noexcept
    {
        return static_cast<std::uint32_t>(blue)
            | (static_cast<std::uint32_t>(green) << 8)
            | (static_cast<std::uint32_t>(red) << 16)
            | (static_cast<std::uint32_t>(alpha) << 24);
    }

    [[nodiscard]] static int GetBlue(std::uint32_t pixel) noexcept
    {
        return static_cast<int>(pixel & 0xFFu);
    }

    [[nodiscard]] static int GetGreen(std::uint32_t pixel) noexcept
    {
        return static_cast<int>((pixel >> 8) & 0xFFu);
    }

    [[nodiscard]] static int GetRed(std::uint32_t pixel) noexcept
    {
        return static_cast<int>((pixel >> 16) & 0xFFu);
    }

    static void CopySurfacePixels(const GdiSurface& surface, std::vector<std::uint32_t>& pixels)
    {
        const size_t pixelCount = static_cast<size_t>(surface.Width()) * static_cast<size_t>(surface.Height());
        pixels.resize(pixelCount);
        std::memcpy(pixels.data(), surface.Bits(), pixelCount * sizeof(std::uint32_t));
    }

    [[nodiscard]] static bool CaptureScreenPixels(const NativeRect& rect, int width, int height, std::vector<std::uint32_t>& pixels)
    {
        GdiSurface surface;
        if (!surface.Create(width, height))
        {
            return false;
        }

        if (!BitBlt(surface.MemoryDc(), 0, 0, width, height, surface.ScreenDc(), rect.Left, rect.Top, SRCCOPY))
        {
            return false;
        }

        CopySurfacePixels(surface, pixels);
        return true;
    }

    [[nodiscard]] static bool CaptureWindowPixels(HWND hwnd, const NativeRect& bounds, std::vector<std::uint32_t>& pixels)
    {
        const int width = bounds.Width();
        const int height = bounds.Height();
        if (width <= 0 || height <= 0 || hwnd == nullptr)
        {
            return false;
        }

        GdiSurface surface;
        if (!surface.Create(width, height))
        {
            return false;
        }

        if (!PrintWindow(hwnd, surface.MemoryDc(), PwRenderFullContent) && !PrintWindow(hwnd, surface.MemoryDc(), 0))
        {
            return false;
        }

        CopySurfacePixels(surface, pixels);
        return true;
    }

    struct DesktopSearchContext
    {
        HWND Host{};
    };

    static BOOL CALLBACK DesktopHostEnumCallback(HWND hwnd, LPARAM lParam)
    {
        auto* context = reinterpret_cast<DesktopSearchContext*>(lParam);
        if (context == nullptr)
        {
            return TRUE;
        }

        if (FindWindowExW(hwnd, nullptr, L"SHELLDLL_DefView", nullptr) != nullptr)
        {
            context->Host = hwnd;
            return FALSE;
        }

        return TRUE;
    }

    [[nodiscard]] static HWND FindDesktopHostWindow()
    {
        DesktopSearchContext context{};
        EnumWindows(DesktopHostEnumCallback, reinterpret_cast<LPARAM>(&context));
        return context.Host;
    }

    [[nodiscard]] static bool CaptureDesktopPixels(const NativeRect& virtualScreenBounds, std::vector<std::uint32_t>& pixels)
    {
        auto tryCaptureWindow = [&](HWND hwnd) {
            return hwnd != nullptr && CaptureWindowPixels(hwnd, virtualScreenBounds, pixels);
            };

        if (tryCaptureWindow(GetDesktopWindow()))
        {
            return true;
        }

        if (tryCaptureWindow(GetShellWindow()))
        {
            return true;
        }

        if (tryCaptureWindow(FindWindowW(L"Progman", nullptr)))
        {
            return true;
        }

        const HWND desktopHost = FindDesktopHostWindow();
        if (desktopHost != nullptr)
        {
            if (tryCaptureWindow(desktopHost))
            {
                return true;
            }

            if (tryCaptureWindow(FindWindowExW(nullptr, desktopHost, L"WorkerW", nullptr)))
            {
                return true;
            }
        }

        return false;
    }

    static void BlitPixels(const std::vector<std::uint32_t>& source, const NativeRect& sourceRect, std::vector<std::uint32_t>& destination, const NativeRect& destinationRect)
    {
        const NativeRect overlap = Intersect(sourceRect, destinationRect);
        if (overlap.IsEmpty())
        {
            return;
        }

        const int sourceWidth = sourceRect.Width();
        const int destinationWidth = destinationRect.Width();
        const int copyWidth = overlap.Width();
        const int copyHeight = overlap.Height();
        const int sourceStartX = overlap.Left - sourceRect.Left;
        const int sourceStartY = overlap.Top - sourceRect.Top;
        const int destinationStartX = overlap.Left - destinationRect.Left;
        const int destinationStartY = overlap.Top - destinationRect.Top;

        for (int row = 0; row < copyHeight; ++row)
        {
            const size_t sourceIndex = static_cast<size_t>(sourceStartY + row) * static_cast<size_t>(sourceWidth) + static_cast<size_t>(sourceStartX);
            const size_t destinationIndex = static_cast<size_t>(destinationStartY + row) * static_cast<size_t>(destinationWidth) + static_cast<size_t>(destinationStartX);
            std::memcpy(destination.data() + destinationIndex, source.data() + sourceIndex, static_cast<size_t>(copyWidth) * sizeof(std::uint32_t));
        }
    }

    static void ApplyTint(std::vector<std::uint32_t>& pixels, COLORREF tintColor, BYTE tintOpacity)
    {
        if (tintOpacity == 0)
        {
            return;
        }

        const int sourceWeight = 255 - static_cast<int>(tintOpacity);
        const int tintWeight = static_cast<int>(tintOpacity);
        const int tintBlue = static_cast<int>(GetBValue(tintColor));
        const int tintGreen = static_cast<int>(GetGValue(tintColor));
        const int tintRed = static_cast<int>(GetRValue(tintColor));

        for (std::uint32_t& pixel : pixels)
        {
            const int blue = (GetBlue(pixel) * sourceWeight + tintBlue * tintWeight + 127) / 255;
            const int green = (GetGreen(pixel) * sourceWeight + tintGreen * tintWeight + 127) / 255;
            const int red = (GetRed(pixel) * sourceWeight + tintRed * tintWeight + 127) / 255;
            pixel = (pixel & 0xFF000000u) | (MakePixel(static_cast<std::uint8_t>(blue), static_cast<std::uint8_t>(green), static_cast<std::uint8_t>(red), 0) & 0x00FFFFFFu);
        }
    }

    static void SetAlpha(std::vector<std::uint32_t>& pixels, BYTE alpha)
    {
        for (std::uint32_t& pixel : pixels)
        {
            pixel = (pixel & 0x00FFFFFFu) | (static_cast<std::uint32_t>(alpha) << 24);
        }
    }

    [[nodiscard]] static BYTE GetEffectTintOpacity(BYTE opacity) noexcept
    {
        const int calculated = std::clamp(static_cast<int>(opacity) / 3, 0, 96);
        return static_cast<BYTE>(calculated);
    }

    static void ApplyBoxBlur(std::vector<std::uint32_t>& pixels, int width, int height, int radius)
    {
        if (radius <= 0 || width <= 1 || height <= 1)
        {
            return;
        }

        const int clampedRadius = std::clamp(radius, 1, 128);
        const int kernelSize = clampedRadius * 2 + 1;
        std::vector<std::uint32_t> temporary(pixels.size(), 0);

        for (int y = 0; y < height; ++y)
        {
            int sumBlue = 0;
            int sumGreen = 0;
            int sumRed = 0;

            for (int offset = -clampedRadius; offset <= clampedRadius; ++offset)
            {
                const int sampleX = std::clamp(offset, 0, width - 1);
                const size_t sampleIndex = static_cast<size_t>(y) * static_cast<size_t>(width) + static_cast<size_t>(sampleX);
                const std::uint32_t sample = pixels[sampleIndex];
                sumBlue += GetBlue(sample);
                sumGreen += GetGreen(sample);
                sumRed += GetRed(sample);
            }

            for (int x = 0; x < width; ++x)
            {
                const size_t destinationIndex = static_cast<size_t>(y) * static_cast<size_t>(width) + static_cast<size_t>(x);
                temporary[destinationIndex] = MakePixel(
                    static_cast<std::uint8_t>(sumBlue / kernelSize),
                    static_cast<std::uint8_t>(sumGreen / kernelSize),
                    static_cast<std::uint8_t>(sumRed / kernelSize),
                    255);

                const int removeX = std::clamp(x - clampedRadius, 0, width - 1);
                const int addX = std::clamp(x + clampedRadius + 1, 0, width - 1);
                const size_t removeIndex = static_cast<size_t>(y) * static_cast<size_t>(width) + static_cast<size_t>(removeX);
                const size_t addIndex = static_cast<size_t>(y) * static_cast<size_t>(width) + static_cast<size_t>(addX);
                const std::uint32_t removeSample = pixels[removeIndex];
                const std::uint32_t addSample = pixels[addIndex];
                sumBlue += GetBlue(addSample) - GetBlue(removeSample);
                sumGreen += GetGreen(addSample) - GetGreen(removeSample);
                sumRed += GetRed(addSample) - GetRed(removeSample);
            }
        }

        for (int x = 0; x < width; ++x)
        {
            int sumBlue = 0;
            int sumGreen = 0;
            int sumRed = 0;

            for (int offset = -clampedRadius; offset <= clampedRadius; ++offset)
            {
                const int sampleY = std::clamp(offset, 0, height - 1);
                const size_t sampleIndex = static_cast<size_t>(sampleY) * static_cast<size_t>(width) + static_cast<size_t>(x);
                const std::uint32_t sample = temporary[sampleIndex];
                sumBlue += GetBlue(sample);
                sumGreen += GetGreen(sample);
                sumRed += GetRed(sample);
            }

            for (int y = 0; y < height; ++y)
            {
                const size_t destinationIndex = static_cast<size_t>(y) * static_cast<size_t>(width) + static_cast<size_t>(x);
                pixels[destinationIndex] = MakePixel(
                    static_cast<std::uint8_t>(sumBlue / kernelSize),
                    static_cast<std::uint8_t>(sumGreen / kernelSize),
                    static_cast<std::uint8_t>(sumRed / kernelSize),
                    255);

                const int removeY = std::clamp(y - clampedRadius, 0, height - 1);
                const int addY = std::clamp(y + clampedRadius + 1, 0, height - 1);
                const size_t removeIndex = static_cast<size_t>(removeY) * static_cast<size_t>(width) + static_cast<size_t>(x);
                const size_t addIndex = static_cast<size_t>(addY) * static_cast<size_t>(width) + static_cast<size_t>(x);
                const std::uint32_t removeSample = temporary[removeIndex];
                const std::uint32_t addSample = temporary[addIndex];
                sumBlue += GetBlue(addSample) - GetBlue(removeSample);
                sumGreen += GetGreen(addSample) - GetGreen(removeSample);
                sumRed += GetRed(addSample) - GetRed(removeSample);
            }
        }
    }

    [[nodiscard]] static bool IsPseudoSourceWindow(HWND hwnd, HWND protectedWindow)
    {
        if (hwnd == nullptr || hwnd == protectedWindow || !IsWindow(hwnd) || !IsWindowVisible(hwnd) || IsIconic(hwnd) || IsCloaked(hwnd))
        {
            return false;
        }

        if (GetAncestor(hwnd, GA_ROOT) != hwnd)
        {
            return false;
        }

        wchar_t className[128]{};
        if (GetClassNameW(hwnd, className, 128) > 0)
        {
            const std::wstring_view classNameView{ className };
            if (classNameView == OverlayWindowClassName || classNameView == EngineWindowClassName)
            {
                return false;
            }
        }

        return true;
    }

    [[nodiscard]] static std::vector<PseudoSourceWindow> EnumeratePseudoSourceWindows(HWND protectedWindow)
    {
        std::vector<PseudoSourceWindow> windows;
        if (protectedWindow == nullptr)
        {
            return windows;
        }

        for (HWND hwnd = GetWindow(protectedWindow, GW_HWNDNEXT); hwnd != nullptr; hwnd = GetWindow(hwnd, GW_HWNDNEXT))
        {
            if (!IsPseudoSourceWindow(hwnd, protectedWindow))
            {
                continue;
            }

            const NativeRect bounds = GetWindowBounds(hwnd);
            if (bounds.IsEmpty())
            {
                continue;
            }

            windows.push_back(PseudoSourceWindow{ hwnd, bounds });
        }

        return windows;
    }

    void RenderSolidFill(int width, int height, std::vector<std::uint32_t>& pixels) const
    {
        const size_t pixelCount = static_cast<size_t>(width) * static_cast<size_t>(height);
        const std::uint32_t color = MakePixel(static_cast<std::uint8_t>(GetBValue(m_color)), static_cast<std::uint8_t>(GetGValue(m_color)), static_cast<std::uint8_t>(GetRValue(m_color)), m_opacity);
        pixels.assign(pixelCount, color);
    }

    void RenderBlur(int width, int height, std::vector<std::uint32_t>& pixels) const
    {
        const size_t pixelCount = static_cast<size_t>(width) * static_cast<size_t>(height);
        const std::uint32_t fallbackColor = MakePixel(static_cast<std::uint8_t>(GetBValue(m_color)), static_cast<std::uint8_t>(GetGValue(m_color)), static_cast<std::uint8_t>(GetRValue(m_color)), 0xFF);
        pixels.assign(pixelCount, fallbackColor);

        bool hasBasePixels = false;
        const NativeRect protectedBounds = GetWindowBounds(m_state.ProtectedWindow);
        if (!protectedBounds.IsEmpty())
        {
            std::vector<std::uint32_t> protectedPixels;
            if (CaptureWindowPixels(m_state.ProtectedWindow, protectedBounds, protectedPixels))
            {
                BlitPixels(protectedPixels, protectedBounds, pixels, m_state.Rect);
                hasBasePixels = true;
            }
        }

        if (!hasBasePixels && CaptureScreenPixels(m_state.Rect, width, height, pixels))
        {
            hasBasePixels = true;
        }

        if (!hasBasePixels)
        {
            RenderSolidFill(width, height, pixels);
            return;
        }

        ApplyBoxBlur(pixels, width, height, m_blurRadius);
        ApplyTint(pixels, m_color, GetEffectTintOpacity(m_opacity));
        SetAlpha(pixels, m_opacity);
    }

    void RenderPseudoTransparent(int width, int height, std::vector<std::uint32_t>& pixels) const
    {
        const size_t pixelCount = static_cast<size_t>(width) * static_cast<size_t>(height);
        const std::uint32_t fallback = MakePixel(static_cast<std::uint8_t>(GetBValue(m_color)), static_cast<std::uint8_t>(GetGValue(m_color)), static_cast<std::uint8_t>(GetRValue(m_color)), 0xFF);
        pixels.assign(pixelCount, fallback);

        bool hasBasePixels = false;

        const NativeRect virtualScreenBounds = GetVirtualScreenBounds();
        if (!virtualScreenBounds.IsEmpty())
        {
            std::vector<std::uint32_t> desktopPixels;
            if (CaptureDesktopPixels(virtualScreenBounds, desktopPixels))
            {
                BlitPixels(desktopPixels, virtualScreenBounds, pixels, m_state.Rect);
                hasBasePixels = true;
            }
        }

        if (!hasBasePixels)
        {
            std::vector<std::uint32_t> screenPixels;
            if (CaptureScreenPixels(m_state.Rect, width, height, screenPixels))
            {
                pixels = std::move(screenPixels);
                hasBasePixels = true;
            }
        }

        const std::vector<PseudoSourceWindow> sourceWindows = EnumeratePseudoSourceWindows(m_state.ProtectedWindow);
        for (auto iterator = sourceWindows.rbegin(); iterator != sourceWindows.rend(); ++iterator)
        {
            if (Intersect(iterator->Bounds, m_state.Rect).IsEmpty())
            {
                continue;
            }

            std::vector<std::uint32_t> windowPixels;
            if (CaptureWindowPixels(iterator->Hwnd, iterator->Bounds, windowPixels))
            {
                BlitPixels(windowPixels, iterator->Bounds, pixels, m_state.Rect);
            }
        }

        ApplyTint(pixels, m_color, GetEffectTintOpacity(m_opacity));
        SetAlpha(pixels, m_opacity);
    }

    void RenderPixels(int width, int height, std::vector<std::uint32_t>& pixels) const
    {
        switch (m_state.Type)
        {
        case EffectType::SolidFill:
            RenderSolidFill(width, height, pixels);
            break;
        case EffectType::Blur:
            RenderBlur(width, height, pixels);
            break;
        case EffectType::PseudoTransparentExperimental:
            RenderPseudoTransparent(width, height, pixels);
            break;
        default:
            RenderSolidFill(width, height, pixels);
            break;
        }
    }

    void ApplyLayeredPixels(int width, int height, const std::vector<std::uint32_t>& pixels) const
    {
        const size_t requiredPixelCount = static_cast<size_t>(width) * static_cast<size_t>(height);
        if (pixels.size() != requiredPixelCount)
        {
            throw std::runtime_error{ "Invalid overlay pixel size" };
        }

        GdiSurface surface;
        if (!surface.Create(width, height))
        {
            throw std::runtime_error{ "CreateDIBSection failed" };
        }

        std::memcpy(surface.Bits(), pixels.data(), requiredPixelCount * sizeof(std::uint32_t));

        POINT destinationPoint{ m_state.Rect.Left, m_state.Rect.Top };
        POINT sourcePoint{ 0, 0 };
        SIZE windowSize{ width, height };
        BLENDFUNCTION blendFunction{};
        blendFunction.BlendOp = AC_SRC_OVER;
        blendFunction.BlendFlags = 0;
        blendFunction.SourceConstantAlpha = 255;
        blendFunction.AlphaFormat = AC_SRC_ALPHA;

        if (!UpdateLayeredWindow(m_hwnd, surface.ScreenDc(), &destinationPoint, &windowSize, surface.MemoryDc(), &sourcePoint, 0, &blendFunction, ULW_ALPHA))
        {
            throw std::runtime_error{ "UpdateLayeredWindow failed" };
        }
    }

    void Show() const
    {
        const bool protectedTopMost = IsTopMostWindow(m_state.ProtectedWindow);
        HWND insertAfter = FindInsertAfterForProtectedWindow(m_hwnd, m_state.ProtectedWindow, protectedTopMost);
#ifdef _DEBUG
        SetLastError(ERROR_SUCCESS);
#endif
        const BOOL positioned = SetWindowPos(
            m_hwnd,
            insertAfter,
            m_state.Rect.Left,
            m_state.Rect.Top,
            m_state.Rect.Width(),
            m_state.Rect.Height(),
            SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_SHOWWINDOW);
        const bool overlayAbove = IsOverlayAboveProtectedWindow(m_hwnd, m_state.ProtectedWindow);

#ifdef _DEBUG
        const DWORD positionError = positioned ? ERROR_SUCCESS : GetLastError();
        WriteDebugZOrderIfChanged(insertAfter, positioned != FALSE, positionError, overlayAbove);
#endif

        if (!positioned || !overlayAbove)
        {
            g_log.Write(LogLevel::Warning, L"Overlay", L"オーバーレイの Z オーダー更新に失敗しました");
        }

        ShowWindow(m_hwnd, SW_SHOWNOACTIVATE);
    }

#ifdef _DEBUG
    void WriteDebugZOrderIfChanged(HWND insertAfter, bool positioned, DWORD positionError, bool overlayAbove) const
    {
        std::wstringstream stream;
        stream << L"rect=" << FormatRect(m_state.Rect)
            << L" positioned=" << (positioned ? L"true" : L"false")
            << L" setWindowPosError=" << positionError
            << L" overlayAboveProtected=" << (overlayAbove ? L"true" : L"false")
            << L" insertAfter=" << FormatInsertAfterHwnd(insertAfter)
            << L" insertAfterDiag={" << FormatWindowDiagnostics(insertAfter) << L"}"
            << L" protected={" << FormatWindowDiagnostics(m_state.ProtectedWindow) << L"}"
            << L" overlay={" << FormatWindowDiagnostics(m_hwnd) << L"}";

        const std::wstring message = stream.str();
        const ULONGLONG now = GetTickCount64();
        if (message == m_lastDebugZOrderMessage && now - m_lastDebugZOrderTick < 500)
        {
            return;
        }

        m_lastDebugZOrderMessage = message;
        m_lastDebugZOrderTick = now;
        g_log.Write(LogLevel::Trace, L"DebugZOrder", message, {}, m_state.ProtectedWindow);
    }
#endif

    [[nodiscard]] bool IsSameUpdate(const OverlayUpdate& update) const noexcept
    {
        return m_state.Rect.Left == update.Rect.Left
            && m_state.Rect.Top == update.Rect.Top
            && m_state.Rect.Right == update.Rect.Right
            && m_state.Rect.Bottom == update.Rect.Bottom
            && m_state.Type == update.Type
            && m_state.ProtectedWindow == update.ProtectedWindow
            && m_state.Effect.SolidColor == update.Effect.SolidColor
            && m_state.Effect.Opacity == update.Effect.Opacity
            && m_state.Effect.BlurRadius == update.Effect.BlurRadius;
    }

    [[nodiscard]] bool ShouldRedraw(const OverlayUpdate& update) const noexcept
    {
        if (m_lastRenderTick == 0)
        {
            return true;
        }

        if (update.Type == EffectType::SolidFill)
        {
            return m_state.Type != update.Type
                || m_state.Rect.Width() != update.Rect.Width()
                || m_state.Rect.Height() != update.Rect.Height()
                || m_state.ProtectedWindow != update.ProtectedWindow
                || m_state.Effect.SolidColor != update.Effect.SolidColor
                || m_state.Effect.Opacity != update.Effect.Opacity;
        }

        const ULONGLONG now = GetTickCount64();
        if (!IsSameUpdate(update))
        {
            return now - m_lastRenderTick >= std::clamp(update.RedrawIntervalMs, EvaluationIntervalMinMs, EvaluationIntervalMaxMs);
        }

        return now - m_lastRenderTick >= 300;
    }

    void Hide() const
    {
        ShowWindow(m_hwnd, SW_HIDE);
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
    OverlayUpdate m_state{};
    COLORREF m_color{ RGB(16, 16, 16) };
    BYTE m_opacity{ 230 };
    int m_blurRadius{ 24 };
    ULONGLONG m_lastRenderTick{};
#ifdef _DEBUG
    mutable std::wstring m_lastDebugZOrderMessage{};
    mutable ULONGLONG m_lastDebugZOrderTick{};
#endif
};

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
        m_foregroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, nullptr, WinEventProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        SetTimer(m_messageWindow, EvaluationTimerId, m_evaluationIntervalMs, nullptr);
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

        if (m_foregroundHook != nullptr)
        {
            UnhookWinEvent(m_foregroundHook);
            m_foregroundHook = nullptr;
        }

        if (m_messageWindow != nullptr)
        {
            KillTimer(m_messageWindow, EvaluationTimerId);
            DestroyWindow(m_messageWindow);
            m_messageWindow = nullptr;
        }

        m_isEvaluateMessageQueued.store(false);
        m_hasPendingEvaluation.store(false);
        m_isEvaluating.store(false);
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

    void SetEvaluationInterval(int intervalMs)
    {
        const UINT clampedInterval = static_cast<UINT>(std::clamp(intervalMs, static_cast<int>(EvaluationIntervalMinMs), static_cast<int>(EvaluationIntervalMaxMs)));

        std::scoped_lock lock{ m_mutex };
        m_evaluationIntervalMs = clampedInterval;
        if (m_messageWindow != nullptr)
        {
            KillTimer(m_messageWindow, EvaluationTimerId);
            SetTimer(m_messageWindow, EvaluationTimerId, m_evaluationIntervalMs, nullptr);
        }
    }

    void SetIntegrityFilter(int filter)
    {
        IntegrityFilter nextFilter = IntegrityFilter::All;
        if (filter == static_cast<int>(IntegrityFilter::MediumOrLower))
        {
            nextFilter = IntegrityFilter::MediumOrLower;
        }
        else if (filter == static_cast<int>(IntegrityFilter::HighOrHigher))
        {
            nextFilter = IntegrityFilter::HighOrHigher;
        }

        std::scoped_lock lock{ m_mutex };
        m_integrityFilter = nextFilter;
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

    [[nodiscard]] std::wstring GetMonitorsJson()
    {
        const auto screens = EnumerateMonitors();
        std::wstringstream stream;
        stream << L'[';
        for (size_t index = 0; index < screens.size(); ++index)
        {
            const MonitorDescriptor& screen = screens[index];
            if (index > 0)
            {
                stream << L',';
            }

            stream << L"{\"MonitorId\":";
            AppendJsonString(stream, screen.MonitorId);
            stream << L",\"DeviceName\":";
            AppendJsonString(stream, screen.DeviceName);
            stream << L",\"WindowsDisplayNumber\":";
            AppendJsonString(stream, screen.WindowsDisplayNumber);
            stream << L",\"RawDeviceName\":";
            AppendJsonString(stream, screen.RawDeviceName);
            stream << L",\"DeviceInterfaceName\":";
            AppendJsonString(stream, screen.DeviceInterfaceName);
            stream << L",\"DeviceInstanceId\":";
            AppendJsonString(stream, screen.DeviceInstanceId);
            stream << L",\"EdidSerial\":";
            AppendJsonString(stream, screen.EdidSerial);
            stream << L",\"DuplicateTargetIdentifiers\":";
            AppendJsonStringArray(stream, screen.DuplicateTargetIdentifiers);
            stream << L",\"Bounds\":";
            AppendRectJson(stream, screen.Bounds);
            stream << L",\"WorkArea\":";
            AppendRectJson(stream, screen.WorkArea);
            stream << L",\"IsPrimary\":" << (screen.IsPrimary ? L"true" : L"false")
                << L",\"IsConnected\":" << (screen.IsConnected ? L"true" : L"false")
                << L",\"IsDuplicateSource\":" << (screen.IsDuplicateSource ? L"true" : L"false")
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
            stream << L",\"IntersectingMonitors\":[";
            for (size_t screenIndex = 0; screenIndex < status.IntersectingMonitors.size(); ++screenIndex)
            {
                if (screenIndex > 0)
                {
                    stream << L',';
                }
                AppendJsonString(stream, status.IntersectingMonitors[screenIndex]);
            }
            stream << L"],\"EffectType\":" << static_cast<int>(status.RuleEffectType) << L'}';
        }
        stream << L"]}";
        return stream.str();
    }

    void EvaluateFromMessage()
    {
        {
            std::scoped_lock lock{ m_mutex };
            m_isEvaluateMessageQueued.store(false);
            m_isEvaluating.store(true);
            try
            {
                EvaluateCore();
            }
            catch (...)
            {
                m_isEvaluating.store(false);
                throw;
            }

            m_isEvaluating.store(false);
        }

        if (m_hasPendingEvaluation.exchange(false))
        {
            PostEvaluate();
        }
    }

    void PostEvaluate()
    {
        if (m_messageWindow == nullptr)
        {
            return;
        }

        if (!m_isEvaluateMessageQueued.exchange(true))
        {
            if (!PostMessageW(m_messageWindow, WmEvaluate, 0, 0))
            {
                m_isEvaluateMessageQueued.store(false);
                g_log.Write(LogLevel::Warning, L"ProtectionCore", L"評価要求メッセージの送信に失敗しました");
            }
        }
        else
        {
            if (m_isEvaluating.load())
            {
                m_hasPendingEvaluation.store(true);
            }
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
        NativeRect bounds = GetWindowBounds(hwnd);
        std::wstring executablePath = ResolveWindowExecutablePath(hwnd, processId);

        if (bounds.IsEmpty() || executablePath.empty())
        {
            return std::nullopt;
        }

        std::wstring displayName = GetFileStem(executablePath);
        if (displayName.empty())
        {
            displayName = executablePath;
        }

        return RunningWindowInfo{ hwnd, static_cast<int>(processId), executablePath, displayName, title, bounds };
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
        std::vector<MonitorDescriptor>* Monitors{};
        int Generation{};
    };

    static BOOL CALLBACK MonitorEnumCallback(HMONITOR monitor, HDC, LPRECT, LPARAM data)
    {
        auto* context = reinterpret_cast<EnumMonitorContext*>(data);
        if (context == nullptr || context->Monitors == nullptr)
        {
            return TRUE;
        }

        MONITORINFOEXW monitorInfo{};
        monitorInfo.cbSize = sizeof(monitorInfo);
        if (GetMonitorInfoW(monitor, &monitorInfo))
        {
            std::wstring deviceName{ monitorInfo.szDevice };
            context->Monitors->push_back(MonitorDescriptor{
                deviceName,
                deviceName,
                {},
                deviceName,
                {},
                {},
                {},
                {},
                NativeRect{ monitorInfo.rcMonitor.left, monitorInfo.rcMonitor.top, monitorInfo.rcMonitor.right, monitorInfo.rcMonitor.bottom },
                NativeRect{ monitorInfo.rcWork.left, monitorInfo.rcWork.top, monitorInfo.rcWork.right, monitorInfo.rcWork.bottom },
                (monitorInfo.dwFlags & MONITORINFOF_PRIMARY) != 0,
                true,
                false,
                context->Generation });
        }

        return TRUE;
    }

    [[nodiscard]] std::vector<MonitorDescriptor> EnumerateMonitors()
    {
        std::vector<MonitorDescriptor> screens;
        ++m_topologyGeneration;
        EnumMonitorContext context{ &screens, m_topologyGeneration };
        EnumDisplayMonitors(nullptr, nullptr, MonitorEnumCallback, reinterpret_cast<LPARAM>(&context));
        const std::unordered_map<std::wstring, ActiveDisplaySource> activeSourcesByGdiDeviceName = EnumerateActiveDisplaySources();
        const std::vector<MonitorIdentity> identities = EnumerateMonitorIdentities();

        std::unordered_map<std::wstring, MonitorIdentity> identitiesByInterfaceName;
        std::unordered_map<std::wstring, MonitorIdentity> identitiesByInstanceId;
        for (const MonitorIdentity& identity : identities)
        {
            if (!identity.DeviceInterfaceName.empty())
            {
                identitiesByInterfaceName[NormalizeIdentifier(identity.DeviceInterfaceName)] = identity;
            }

            if (!identity.DeviceInstanceId.empty())
            {
                identitiesByInstanceId[NormalizeIdentifier(identity.DeviceInstanceId)] = identity;
            }
        }

        std::ranges::sort(screens, [](const MonitorDescriptor& first, const MonitorDescriptor& second) {
            return first.RawDeviceName < second.RawDeviceName;
            });

        std::set<std::wstring> connectedIdentityKeys;
        for (size_t index = 0; index < screens.size(); ++index)
        {
            std::wstring normalizedName = std::to_wstring(index + 1);
            MonitorIdentity identity;

            const auto activeSource = activeSourcesByGdiDeviceName.find(NormalizeIdentifier(screens[index].RawDeviceName));
            if (activeSource != activeSourcesByGdiDeviceName.end())
            {
                identity = activeSource->second.PreferredIdentity;
            }

            const auto setupIdentity = identitiesByInterfaceName.find(NormalizeIdentifier(identity.DeviceInterfaceName));
            if (setupIdentity != identitiesByInterfaceName.end())
            {
                FillMissingMonitorIdentity(identity, setupIdentity->second);
            }

            const auto instanceIdentity = identitiesByInstanceId.find(NormalizeIdentifier(identity.DeviceInstanceId));
            if (instanceIdentity != identitiesByInstanceId.end())
            {
                FillMissingMonitorIdentity(identity, instanceIdentity->second);
            }

            screens[index].WindowsDisplayNumber = normalizedName;
            screens[index].DeviceInterfaceName = identity.DeviceInterfaceName;
            screens[index].DeviceInstanceId = identity.DeviceInstanceId;
            screens[index].EdidSerial = identity.EdidSerial;
            screens[index].MonitorId = BuildStableMonitorId(identity, normalizedName, screens[index].RawDeviceName);
            screens[index].DeviceName = BuildMonitorDeviceName(identity, normalizedName);
            screens[index].IsConnected = true;
            screens[index].IsDuplicateSource = activeSource != activeSourcesByGdiDeviceName.end() &&
                activeSource->second.TargetCount > 1;

            if (activeSource != activeSourcesByGdiDeviceName.end())
            {
                for (MonitorIdentity duplicateTargetIdentity : activeSource->second.TargetIdentities)
                {
                    const auto duplicateSetupIdentity = identitiesByInterfaceName.find(NormalizeIdentifier(duplicateTargetIdentity.DeviceInterfaceName));
                    if (duplicateSetupIdentity != identitiesByInterfaceName.end())
                    {
                        FillMissingMonitorIdentity(duplicateTargetIdentity, duplicateSetupIdentity->second);
                    }

                    const auto duplicateInstanceIdentity = identitiesByInstanceId.find(NormalizeIdentifier(duplicateTargetIdentity.DeviceInstanceId));
                    if (duplicateInstanceIdentity != identitiesByInstanceId.end())
                    {
                        FillMissingMonitorIdentity(duplicateTargetIdentity, duplicateInstanceIdentity->second);
                    }

                    AddMonitorIdentifier(screens[index].DuplicateTargetIdentifiers, duplicateTargetIdentity.DeviceInterfaceName);
                    AddMonitorIdentifier(screens[index].DuplicateTargetIdentifiers, duplicateTargetIdentity.DeviceInstanceId);
                    AddMonitorIdentifier(screens[index].DuplicateTargetIdentifiers, duplicateTargetIdentity.EdidSerial);
                    AddMonitorIdentifier(
                        screens[index].DuplicateTargetIdentifiers,
                        BuildStableMonitorId(duplicateTargetIdentity, normalizedName, screens[index].RawDeviceName));
                }
            }

            AddMonitorIdentifier(connectedIdentityKeys, screens[index].DeviceInterfaceName);
            AddMonitorIdentifier(connectedIdentityKeys, screens[index].DeviceInstanceId);
            AddMonitorIdentifier(connectedIdentityKeys, screens[index].EdidSerial);
            AddMonitorIdentifier(connectedIdentityKeys, screens[index].MonitorId);
            for (const std::wstring& duplicateTargetIdentifier : screens[index].DuplicateTargetIdentifiers)
            {
                AddMonitorIdentifier(connectedIdentityKeys, duplicateTargetIdentifier);
            }
        }

        std::vector<MonitorDescriptor> disconnectedScreens;
        std::set<std::wstring> appendedDisconnectedIds;
        for (const MonitorIdentity& identity : identities)
        {
            if (!HasUsableDisconnectedMonitorIdentity(identity))
            {
                continue;
            }

            const std::wstring interfaceKey = NormalizeIdentifier(identity.DeviceInterfaceName);
            const std::wstring instanceKey = NormalizeIdentifier(identity.DeviceInstanceId);
            const std::wstring edidSerialKey = NormalizeIdentifier(identity.EdidSerial);
            if ((!interfaceKey.empty() && connectedIdentityKeys.contains(interfaceKey)) ||
                (!instanceKey.empty() && connectedIdentityKeys.contains(instanceKey)) ||
                (!edidSerialKey.empty() && connectedIdentityKeys.contains(edidSerialKey)))
            {
                continue;
            }

            const std::wstring monitorId = BuildStableMonitorId(identity, std::wstring_view{}, std::wstring_view{});
            const std::wstring monitorIdKey = NormalizeIdentifier(monitorId);
            if (monitorIdKey.empty() || appendedDisconnectedIds.contains(monitorIdKey))
            {
                continue;
            }

            appendedDisconnectedIds.insert(monitorIdKey);
            disconnectedScreens.push_back(MonitorDescriptor{
                monitorId,
                BuildMonitorDeviceName(identity, std::wstring_view{}),
                {},
                {},
                identity.DeviceInterfaceName,
                identity.DeviceInstanceId,
                identity.EdidSerial,
                {},
                {},
                {},
                false,
                false,
                false,
                m_topologyGeneration });
        }

        std::ranges::sort(disconnectedScreens, [](const MonitorDescriptor& first, const MonitorDescriptor& second) {
            return first.DeviceName == second.DeviceName ? first.MonitorId < second.MonitorId : first.DeviceName < second.DeviceName;
            });
        screens.insert(screens.end(), disconnectedScreens.begin(), disconnectedScreens.end());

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

    static void CALLBACK WinEventProc(HWINEVENTHOOK, DWORD eventType, HWND hwnd, LONG objectId, LONG, DWORD, DWORD)
    {
        if (s_engine == nullptr || hwnd == nullptr)
        {
            return;
        }

        if ((eventType == EVENT_SYSTEM_FOREGROUND && IsWindow(hwnd)) || objectId == OBJID_WINDOW)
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

    struct PreparedRuleMatch
    {
        const AppRule* Rule{};
        std::wstring NormalizedPath{};
    };

    [[nodiscard]] static int GetCurrentMinuteOfDay() noexcept
    {
        SYSTEMTIME localTime{};
        GetLocalTime(&localTime);
        return static_cast<int>(localTime.wHour) * 60 + static_cast<int>(localTime.wMinute);
    }

    [[nodiscard]] static bool IsMinuteInRange(int currentMinute, int startMinute, int endMinute) noexcept
    {
        const int current = std::clamp(currentMinute, 0, MinutesPerDay - 1);
        const int start = std::clamp(startMinute, 0, MinutesPerDay - 1);
        const int end = std::clamp(endMinute, 0, MinutesPerDay - 1);
        if (start == end)
        {
            return true;
        }

        if (start < end)
        {
            return current >= start && current < end;
        }

        return current >= start || current < end;
    }

    [[nodiscard]] static bool MatchesCondition(
        const RuleCondition& condition,
        int monitorCount,
        bool hasDuplicateDisplay,
        bool hasDuplicatedTargetMonitor,
        int currentMinute) noexcept
    {
        if (!condition.IsEnabled)
        {
            return false;
        }

        if (condition.MinMonitorCount > 0 && monitorCount < condition.MinMonitorCount)
        {
            return false;
        }

        if (condition.MaxMonitorCount > 0 && monitorCount > condition.MaxMonitorCount)
        {
            return false;
        }

        if (condition.RequireDuplicateDisplay && !hasDuplicateDisplay)
        {
            return false;
        }

        if (condition.RequireTargetMonitorDuplicated && !hasDuplicatedTargetMonitor)
        {
            return false;
        }

        return !condition.UseTimeRange ||
            IsMinuteInRange(currentMinute, condition.StartMinuteOfDay, condition.EndMinuteOfDay);
    }

    [[nodiscard]] static bool HasDuplicatedTargetMonitor(const AppRule& rule, const std::vector<MonitorDescriptor>& screens)
    {
        return std::ranges::any_of(screens, [&rule](const MonitorDescriptor& screen) {
            return screen.IsDuplicateSource && MatchesMonitorSelection(rule, screen);
            });
    }

    [[nodiscard]] static bool IsRuleActive(
        const AppRule& rule,
        const std::vector<MonitorDescriptor>& screens,
        int monitorCount,
        bool hasDuplicateDisplay,
        int currentMinute)
    {
        if (!rule.IsEnabled)
        {
            return false;
        }

        const bool hasDuplicatedTargetMonitor = HasDuplicatedTargetMonitor(rule, screens);
        if (MatchesCondition(rule.DeactivationCondition, monitorCount, hasDuplicateDisplay, hasDuplicatedTargetMonitor, currentMinute))
        {
            return false;
        }

        return !rule.ActivationCondition.IsEnabled ||
            MatchesCondition(rule.ActivationCondition, monitorCount, hasDuplicateDisplay, hasDuplicatedTargetMonitor, currentMinute);
    }

    [[nodiscard]] static std::vector<PreparedRuleMatch> BuildPreparedRuleMatches(
        const std::vector<AppRule>& rules,
        const std::vector<MonitorDescriptor>& screens,
        int monitorCount,
        bool hasDuplicateDisplay,
        int currentMinute)
    {
        std::vector<PreparedRuleMatch> preparedRules;
        preparedRules.reserve(rules.size());
        for (const AppRule& rule : rules)
        {
            if (!IsRuleActive(rule, screens, monitorCount, hasDuplicateDisplay, currentMinute))
            {
                continue;
            }

            preparedRules.push_back(PreparedRuleMatch{
                &rule,
                NormalizePath(rule.ExecutablePath) });
        }

        return preparedRules;
    }

    [[nodiscard]] static const AppRule* FindRule(const std::vector<PreparedRuleMatch>& preparedRules, std::wstring_view executablePath)
    {
        const std::wstring normalizedPath = NormalizePath(executablePath);
        if (normalizedPath.empty())
        {
            return nullptr;
        }

        for (const PreparedRuleMatch& preparedRule : preparedRules)
        {
            if (preparedRule.NormalizedPath == normalizedPath)
            {
                return preparedRule.Rule;
            }
        }
        return nullptr;
    }

    [[nodiscard]] static std::vector<MonitorDescriptor> GetForbiddenMonitors(const AppRule& rule, const std::vector<MonitorDescriptor>& screens)
    {
        std::vector<MonitorDescriptor> forbiddenMonitors;
        for (const MonitorDescriptor& screen : screens)
        {
            const bool isSelected = MatchesMonitorSelection(rule, screen);
            if ((rule.RuleListMode == ListMode::Blacklist && isSelected) || (rule.RuleListMode == ListMode::Whitelist && !isSelected))
            {
                forbiddenMonitors.push_back(screen);
            }
        }
        return forbiddenMonitors;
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
        const std::vector<MonitorDescriptor> screens = EnumerateMonitors();
        const auto connectedMonitorCount = static_cast<int>(std::ranges::count_if(screens, [](const MonitorDescriptor& screen) noexcept {
            return screen.IsConnected;
            }));
        const bool hasDuplicateDisplay = std::ranges::any_of(screens, [](const MonitorDescriptor& screen) noexcept {
            return screen.IsDuplicateSource;
            });
        const std::vector<PreparedRuleMatch> preparedRules = BuildPreparedRuleMatches(
            rules,
            screens,
            connectedMonitorCount,
            hasDuplicateDisplay,
            GetCurrentMinuteOfDay());
        const std::vector<RunningWindowInfo> windows = EnumerateWindows();
        std::map<std::wstring, OverlayUpdate> overlayUpdates;
        std::vector<ProtectedWindowStatus> statuses;

#ifdef _DEBUG
        std::wstringstream debugEvaluation;
        debugEvaluation << L"rules=" << rules.size() << L" screens=[";
        for (size_t index = 0; index < screens.size(); ++index)
        {
            if (index > 0)
            {
                debugEvaluation << L"; ";
            }

            debugEvaluation << screens[index].MonitorId << L'=' << FormatRect(screens[index].Bounds) << L'/' << screens[index].RawDeviceName;
        }

        debugEvaluation << L"] windows=[";
        for (size_t index = 0; index < windows.size(); ++index)
        {
            if (index > 0)
            {
                debugEvaluation << L", ";
            }

            debugEvaluation << GetFileStem(windows[index].ExecutablePath);
        }
        debugEvaluation << L']';
        for (const RunningWindowInfo& window : windows)
        {
            if (ToLower(GetFileStem(window.ExecutablePath)) != L"taskmgr")
            {
                continue;
            }

            debugEvaluation << L" taskmgr={"
                << FormatProcessSecurityDiagnostics(static_cast<DWORD>(window.ProcessId))
                << L" path=" << window.ExecutablePath
                << L" window={" << FormatWindowDiagnostics(window.Hwnd) << L"}}";
        }
#endif

        for (const RunningWindowInfo& window : windows)
        {
            const AppRule* rule = FindRule(preparedRules, window.ExecutablePath);
            if (rule == nullptr)
            {
                continue;
            }

            if (!MatchesIntegrityFilter(static_cast<DWORD>(window.ProcessId), m_integrityFilter))
            {
                continue;
            }

            const NativeRect bounds = GetWindowBounds(window.Hwnd);
            if (bounds.IsEmpty())
            {
#ifdef _DEBUG
                debugEvaluation << L" | matched-empty hwnd=" << FormatHwnd(window.Hwnd)
                    << L" exe=" << window.ExecutablePath
                    << L" rule=" << rule->RuleId
                    << L" proc={" << FormatProcessSecurityDiagnostics(static_cast<DWORD>(window.ProcessId)) << L"}"
                    << L" window={" << FormatWindowDiagnostics(window.Hwnd) << L"}";
#endif
                continue;
            }

            std::vector<std::wstring> intersectingMonitors;
            const std::vector<MonitorDescriptor> forbiddenMonitors = GetForbiddenMonitors(*rule, screens);

#ifdef _DEBUG
            debugEvaluation << L" | matched hwnd=" << FormatHwnd(window.Hwnd)
                << L" exe=" << window.ExecutablePath
                << L" rule=" << rule->RuleId
                << L" bounds=" << FormatRect(bounds)
                << L" proc={" << FormatProcessSecurityDiagnostics(static_cast<DWORD>(window.ProcessId)) << L"}"
                << L" window={" << FormatWindowDiagnostics(window.Hwnd) << L"}"
                << L" forbidden=[";
            for (size_t index = 0; index < forbiddenMonitors.size(); ++index)
            {
                if (index > 0)
                {
                    debugEvaluation << L',';
                }

                debugEvaluation << forbiddenMonitors[index].MonitorId;
            }
            debugEvaluation << L"] intersections=[";
            bool hasDebugIntersection = false;
#endif

            for (const MonitorDescriptor& screen : forbiddenMonitors)
            {
                const NativeRect intersection = Intersect(bounds, screen.Bounds);
                if (intersection.IsEmpty())
                {
                    continue;
                }

#ifdef _DEBUG
                if (hasDebugIntersection)
                {
                    debugEvaluation << L", ";
                }
                hasDebugIntersection = true;
                debugEvaluation << screen.MonitorId << L':' << FormatRect(intersection);
#endif

                intersectingMonitors.push_back(screen.MonitorId);
                std::wstringstream key;
                key << std::hex << reinterpret_cast<unsigned long long>(window.Hwnd) << L':' << rule->RuleId << L':' << screen.MonitorId;
                overlayUpdates[key.str()] = OverlayUpdate{ intersection, rule->RuleEffectType, rule->Effect, window.Hwnd, m_evaluationIntervalMs };
            }

#ifdef _DEBUG
            debugEvaluation << L']';
#endif

            if (!intersectingMonitors.empty())
            {
                statuses.push_back(ProtectedWindowStatus{ rule->RuleId, window.ProcessId, window.Hwnd, window.WindowTitle, bounds, std::move(intersectingMonitors), rule->RuleEffectType });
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
                    iterator->second->Update(update);
                }
                else
                {
                    m_overlays[key] = std::make_unique<OverlayWindow>(update);
                }
            }
            catch (const std::exception& exception)
            {
                std::wstring message = L"オーバーレイの生成または更新に失敗しました: ";
                const char* what = exception.what();
                message.append(what, what + std::strlen(what));
                g_log.Write(LogLevel::Error, L"Overlay", message);
            }
            catch (...)
            {
                g_log.Write(LogLevel::Error, L"Overlay", L"オーバーレイの生成または更新に失敗しました: unknown exception");
            }
        }

#ifdef _DEBUG
        debugEvaluation << L" overlays=" << overlayUpdates.size() << L" tracked=" << statuses.size();
        WriteDebugEvaluationIfChanged(debugEvaluation.str());
#endif

        m_snapshot = EngineSnapshot{ static_cast<int>(rules.size()), static_cast<int>(statuses.size()), static_cast<int>(m_overlays.size()), g_log.LastError(), std::move(statuses) };
    }

#ifdef _DEBUG
    void WriteDebugEvaluationIfChanged(const std::wstring& message)
    {
        const ULONGLONG now = GetTickCount64();
        if (message == m_lastDebugEvaluationMessage)
        {
            return;
        }

        if (now - m_lastDebugEvaluationTick < 500)
        {
            return;
        }

        m_lastDebugEvaluationMessage = message;
        m_lastDebugEvaluationTick = now;
        g_log.Write(LogLevel::Trace, L"DebugEvaluation", message);
    }
#endif

    mutable std::mutex m_mutex;
    bool m_isStarted{};
    bool m_isProtectionEnabled{ true };
    HWND m_messageWindow{};
    HWINEVENTHOOK m_hook{};
    HWINEVENTHOOK m_foregroundHook{};
    UINT m_evaluationIntervalMs{ EvaluationTimerPeriodMs };
    IntegrityFilter m_integrityFilter{ IntegrityFilter::All };
    int m_topologyGeneration{};
    std::vector<AppRule> m_rules{};
    std::atomic_bool m_isEvaluateMessageQueued{ false };
    std::atomic_bool m_hasPendingEvaluation{ false };
    std::atomic_bool m_isEvaluating{ false };
    std::map<std::wstring, std::unique_ptr<OverlayWindow>> m_overlays{};
    EngineSnapshot m_snapshot{};
#ifdef _DEBUG
    std::wstring m_lastDebugEvaluationMessage{};
    ULONGLONG m_lastDebugEvaluationTick{};
#endif

public:
    static void SetEngineInstance(ProtectionEngine* engine) noexcept
    {
        s_engine = engine;
    }

private:
    static ProtectionEngine* s_engine;
};

ProtectionEngine* ProtectionEngine::s_engine = nullptr;
ProtectionEngine g_engine;

[[nodiscard]] AppRule CreateRule(
    const wchar_t* ruleId,
    const wchar_t* displayName,
    const wchar_t* executablePath,
    int listMode,
    const wchar_t* targetMonitors,
    int effectType,
    const wchar_t* solidColor,
    int opacity,
    int blurRadius,
    int isEnabled,
    int activationConditionEnabled,
    int activationMinMonitorCount,
    int activationMaxMonitorCount,
    int activationRequireDuplicateDisplay,
    int activationRequireTargetMonitorDuplicated,
    int activationUseTimeRange,
    int activationStartMinuteOfDay,
    int activationEndMinuteOfDay,
    int deactivationConditionEnabled,
    int deactivationMinMonitorCount,
    int deactivationMaxMonitorCount,
    int deactivationRequireDuplicateDisplay,
    int deactivationRequireTargetMonitorDuplicated,
    int deactivationUseTimeRange,
    int deactivationStartMinuteOfDay,
    int deactivationEndMinuteOfDay)
{
    AppRule rule;
    rule.RuleId = ToWide(ruleId);
    rule.DisplayName = ToWide(displayName);
    rule.ExecutablePath = ToWide(executablePath);
    rule.RuleListMode = listMode == 0 ? ListMode::Whitelist : ListMode::Blacklist;
    rule.RuleEffectType = static_cast<EffectType>(std::clamp(effectType, 0, static_cast<int>(EffectType::PseudoTransparentExperimental)));
    rule.Effect.SolidColor = ToWide(solidColor);
    rule.Effect.Opacity = std::clamp(opacity, 0, 255);
    rule.Effect.BlurRadius = std::max(0, blurRadius);
    rule.IsEnabled = isEnabled != 0;
    rule.ActivationCondition = RuleCondition{
        activationConditionEnabled != 0,
        std::clamp(activationMinMonitorCount, 0, 64),
        std::clamp(activationMaxMonitorCount, 0, 64),
        activationRequireDuplicateDisplay != 0,
        activationRequireTargetMonitorDuplicated != 0,
        activationUseTimeRange != 0,
        std::clamp(activationStartMinuteOfDay, 0, MinutesPerDay - 1),
        std::clamp(activationEndMinuteOfDay, 0, MinutesPerDay - 1) };
    rule.DeactivationCondition = RuleCondition{
        deactivationConditionEnabled != 0,
        std::clamp(deactivationMinMonitorCount, 0, 64),
        std::clamp(deactivationMaxMonitorCount, 0, 64),
        deactivationRequireDuplicateDisplay != 0,
        deactivationRequireTargetMonitorDuplicated != 0,
        deactivationUseTimeRange != 0,
        std::clamp(deactivationStartMinuteOfDay, 0, MinutesPerDay - 1),
        std::clamp(deactivationEndMinuteOfDay, 0, MinutesPerDay - 1) };

    for (const std::wstring& screen : SplitPipeList(ToWide(targetMonitors)))
    {
        const std::wstring normalizedScreen = NormalizeIdentifier(screen);
        if (!normalizedScreen.empty())
        {
            rule.TargetMonitors.insert(normalizedScreen);
        }
    }

    return rule;
}
}

BOOL APIENTRY DllMain(HMODULE, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        ProtectionEngine::SetEngineInstance(&g_engine);
    }
    else if (reason == DLL_PROCESS_DETACH)
    {
        ProtectionEngine::SetEngineInstance(nullptr);
    }

    return TRUE;
}

[[nodiscard]] int __stdcall MpgStart()
{
    return g_engine.Start();
}

[[nodiscard]] int __stdcall MpgStop()
{
    return g_engine.Stop();
}

[[nodiscard]] int __stdcall MpgSetLogCallback(MpgLogCallback callback)
{
    g_log.SetCallback(callback);
    return 0;
}

[[nodiscard]] int __stdcall MpgSetProtectionEnabled(int isEnabled)
{
    g_engine.SetProtectionEnabled(isEnabled != 0);
    return 0;
}

[[nodiscard]] int __stdcall MpgSetEvaluationInterval(int intervalMs)
{
    g_engine.SetEvaluationInterval(intervalMs);
    return 0;
}

[[nodiscard]] int __stdcall MpgSetIntegrityFilter(int filter)
{
    g_engine.SetIntegrityFilter(filter);
    return 0;
}

[[nodiscard]] int __stdcall MpgClearRules()
{
    g_engine.ClearRules();
    return 0;
}

[[nodiscard]] int __stdcall MpgAddRule(
    const wchar_t* ruleId,
    const wchar_t* displayName,
    const wchar_t* executablePath,
    int listMode,
    const wchar_t* targetMonitors,
    int effectType,
    const wchar_t* solidColor,
    int opacity,
    int blurRadius,
    int isEnabled,
    int activationConditionEnabled,
    int activationMinMonitorCount,
    int activationMaxMonitorCount,
    int activationRequireDuplicateDisplay,
    int activationRequireTargetMonitorDuplicated,
    int activationUseTimeRange,
    int activationStartMinuteOfDay,
    int activationEndMinuteOfDay,
    int deactivationConditionEnabled,
    int deactivationMinMonitorCount,
    int deactivationMaxMonitorCount,
    int deactivationRequireDuplicateDisplay,
    int deactivationRequireTargetMonitorDuplicated,
    int deactivationUseTimeRange,
    int deactivationStartMinuteOfDay,
    int deactivationEndMinuteOfDay)
{
    g_engine.AddRule(CreateRule(
        ruleId,
        displayName,
        executablePath,
        listMode,
        targetMonitors,
        effectType,
        solidColor,
        opacity,
        blurRadius,
        isEnabled,
        activationConditionEnabled,
        activationMinMonitorCount,
        activationMaxMonitorCount,
        activationRequireDuplicateDisplay,
        activationRequireTargetMonitorDuplicated,
        activationUseTimeRange,
        activationStartMinuteOfDay,
        activationEndMinuteOfDay,
        deactivationConditionEnabled,
        deactivationMinMonitorCount,
        deactivationMaxMonitorCount,
        deactivationRequireDuplicateDisplay,
        deactivationRequireTargetMonitorDuplicated,
        deactivationUseTimeRange,
        deactivationStartMinuteOfDay,
        deactivationEndMinuteOfDay));
    return 0;
}

[[nodiscard]] int __stdcall MpgRequestEvaluation()
{
    g_engine.RequestEvaluation();
    return 0;
}

[[nodiscard]] wchar_t* __stdcall MpgGetRunningWindowsJson()
{
    return AllocateString(g_engine.GetRunningWindowsJson());
}

[[nodiscard]] wchar_t* __stdcall MpgGetMonitorsJson()
{
    return AllocateString(g_engine.GetMonitorsJson());
}

[[nodiscard]] wchar_t* __stdcall MpgGetSnapshotJson()
{
    return AllocateString(g_engine.GetSnapshotJson());
}

void __stdcall MpgFreeString(wchar_t* value)
{
    CoTaskMemFree(value);
}

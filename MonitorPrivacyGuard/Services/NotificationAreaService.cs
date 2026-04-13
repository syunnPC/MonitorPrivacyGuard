using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using MonitorPrivacyGuard.Models;

namespace MonitorPrivacyGuard.Services;

public sealed class NotificationAreaService : IDisposable
{
    private const string WindowClassName = "MonitorPrivacyGuard.NotificationAreaWindow";
    private const int TrayIconId = 1;
    private const int WmUserTray = 0x0400 + 47;
    private const int WmUser = 0x0400;
    private const int WmNull = 0x0000;
    private const int WmCommand = 0x0111;
    private const int WmContextMenu = 0x007B;
    private const int WmLButtonUp = 0x0202;
    private const int WmRButtonUp = 0x0205;
    private const int WmLButtonDblClk = 0x0203;
    private const int NinSelect = WmUser;
    private const int NinKeySelect = WmUser + 1;
    private const int ShowCommandId = 1001;
    private const int ToggleCommandId = 1002;
    private const int ExitCommandId = 1003;
    private const int NimAdd = 0x00000000;
    private const int NimModify = 0x00000001;
    private const int NimDelete = 0x00000002;
    private const int NimSetFocus = 0x00000003;
    private const int NimSetVersion = 0x00000004;
    private const int NotifyIconVersion4 = 4;
    private const int NifMessage = 0x00000001;
    private const int NifIcon = 0x00000002;
    private const int NifTip = 0x00000004;
    private const int NifShowTip = 0x00000080;
    private const int RuleCommandIdStart = 2000;
    private const int MfString = 0x0000;
    private const int MfPopup = 0x0010;
    private const int MfSeparator = 0x0800;
    private const int TpmReturnCmd = 0x0100;
    private const int TpmRightButton = 0x0002;
    private const int TpmNoNotify = 0x0080;
    private const int MaxTipLength = 127;
    private const int IconSize = 32;
    private const int IdiApplication = 32512;

    private static readonly ShellNativeMethods.WindowProc s_windowProc = WindowProc;
    private static readonly ConcurrentDictionary<IntPtr, NotificationAreaService> s_instances = [];
    private static bool s_isClassRegistered;

    private readonly IntPtr _hwnd;
    private readonly IntPtr _icon;
    private readonly bool _ownsIcon;
    private readonly Dictionary<int, string> _ruleCommandMap = [];
    private IReadOnlyList<TrayRuleItem> _rules = [];
    private bool _isDisposed;
    private bool _isProtectionEnabled = true;
    private bool _isNotifyIconVersion4Enabled;
    private int _protectedRuleCount;
    private int _trackedWindowCount;
    private int _overlayCount;

    public NotificationAreaService()
    {
        EnsureClassRegistered();
        _icon = CreateTrayIcon();
        _ownsIcon = _icon != IntPtr.Zero;
        if (_icon == IntPtr.Zero)
        {
            _icon = LoadIcon(IntPtr.Zero, new IntPtr(IdiApplication));
        }

        _hwnd = ShellNativeMethods.CreateWindowEx(
            0,
            WindowClassName,
            "Monitor Privacy Guard Notification",
            0,
            0,
            0,
            0,
            0,
            IntPtr.Zero,
            IntPtr.Zero,
            ShellNativeMethods.GetModuleHandle(null),
            IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to create notification area message window.");
        }

        s_instances[_hwnd] = this;
        AddIcon();
    }

    public event EventHandler? ShowRequested;

    public event EventHandler? ToggleProtectionRequested;

    public event EventHandler<string>? RuleToggleRequested;

    public event EventHandler? ExitRequested;

    public void SetConfiguration(GuardConfiguration configuration)
    {
        _isProtectionEnabled = configuration.ProtectionEnabled;
        List<TrayRuleItem> trayRules = new(configuration.Rules.Count);
        foreach (AppRule rule in configuration.Rules)
        {
            trayRules.Add(new TrayRuleItem(
                rule.RuleId,
                string.IsNullOrWhiteSpace(rule.DisplayName) ? rule.ExecutablePath : rule.DisplayName,
                rule.Enabled));
        }

        _rules = trayRules;

        ModifyIcon();
    }

    public void SetStatus(EngineSnapshot snapshot)
    {
        HashSet<string> protectedRuleIds = new(StringComparer.OrdinalIgnoreCase);
        foreach (ProtectedWindowStatus window in snapshot.Windows)
        {
            if (window.IntersectingMonitors.Count > 0)
            {
                _ = protectedRuleIds.Add(window.RuleId);
            }
        }

        _protectedRuleCount = protectedRuleIds.Count;
        _trackedWindowCount = snapshot.TrackedWindowCount;
        _overlayCount = snapshot.OverlayCount;
        ModifyIcon();
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        DeleteIcon();
        s_instances.TryRemove(_hwnd, out _);
        _ = ShellNativeMethods.DestroyWindow(_hwnd);
        if (_ownsIcon)
        {
            _ = DestroyIcon(_icon);
        }
    }

    private static void EnsureClassRegistered()
    {
        if (s_isClassRegistered)
        {
            return;
        }

        ShellNativeMethods.WindowClassEx windowClass = new()
        {
            Size = (uint)Marshal.SizeOf<ShellNativeMethods.WindowClassEx>(),
            WindowProc = s_windowProc,
            Instance = ShellNativeMethods.GetModuleHandle(null),
            ClassName = WindowClassName
        };

        ushort atom = ShellNativeMethods.RegisterClassEx(ref windowClass);
        if (atom == 0)
        {
            int error = Marshal.GetLastWin32Error();
            const int classAlreadyExists = 1410;
            if (error != classAlreadyExists)
            {
                throw new Win32Exception(error, "Failed to register notification area window class.");
            }
        }

        s_isClassRegistered = true;
    }

    private static IntPtr WindowProc(IntPtr hwnd, uint message, UIntPtr wParam, IntPtr lParam)
    {
        if (!s_instances.TryGetValue(hwnd, out NotificationAreaService? service))
        {
            return ShellNativeMethods.DefWindowProc(hwnd, message, wParam, lParam);
        }

        if (message == WmUserTray)
        {
            int notificationEvent = service._isNotifyIconVersion4Enabled
                ? GetLowWord(lParam)
                : lParam.ToInt32();
            if (notificationEvent == WmLButtonUp ||
                notificationEvent == WmLButtonDblClk ||
                notificationEvent == NinSelect ||
                notificationEvent == NinKeySelect)
            {
                service.ShowRequested?.Invoke(service, EventArgs.Empty);
                return IntPtr.Zero;
            }

            if (service._isNotifyIconVersion4Enabled && notificationEvent == WmContextMenu)
            {
                service.ShowContextMenu(GetPointFromWParam(wParam));
                return IntPtr.Zero;
            }

            if (!service._isNotifyIconVersion4Enabled && notificationEvent == WmRButtonUp)
            {
                service.ShowContextMenu(null);
                return IntPtr.Zero;
            }
        }

        if (message == WmCommand)
        {
            int commandId = unchecked((int)(wParam.ToUInt32() & 0xFFFF));
            service.HandleCommand(commandId);
            return IntPtr.Zero;
        }

        return ShellNativeMethods.DefWindowProc(hwnd, message, wParam, lParam);
    }

    private void HandleCommand(int commandId)
    {
        switch (commandId)
        {
            case ShowCommandId:
                ShowRequested?.Invoke(this, EventArgs.Empty);
                break;
            case ToggleCommandId:
                ToggleProtectionRequested?.Invoke(this, EventArgs.Empty);
                break;
            case ExitCommandId:
                ExitRequested?.Invoke(this, EventArgs.Empty);
                break;
            default:
                if (_ruleCommandMap.TryGetValue(commandId, out string? ruleId))
                {
                    RuleToggleRequested?.Invoke(this, ruleId);
                }

                break;
        }
    }

    private void ShowContextMenu(Point? anchorPoint)
    {
        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero)
        {
            return;
        }

        try
        {
            _ruleCommandMap.Clear();
            _ = AppendMenu(menu, MfString, new UIntPtr((uint)ShowCommandId), LocalizedResources.GetString("Tray.Menu.Show"));
            _ = AppendMenu(
                menu,
                MfString,
                new UIntPtr((uint)ToggleCommandId),
                _isProtectionEnabled
                    ? LocalizedResources.GetString("Tray.Menu.Pause")
                    : LocalizedResources.GetString("Tray.Menu.Resume"));
            AppendRulesSubmenu(menu);
            _ = AppendMenu(menu, MfSeparator, UIntPtr.Zero, null);
            _ = AppendMenu(menu, MfString, new UIntPtr((uint)ExitCommandId), LocalizedResources.GetString("Tray.Menu.Exit"));

            Point point = anchorPoint ?? GetCurrentCursorPoint();
            _ = SetForegroundWindow(_hwnd);
            int command = TrackPopupMenu(menu, TpmReturnCmd | TpmRightButton | TpmNoNotify, point.X, point.Y, 0, _hwnd, IntPtr.Zero);
            if (command != 0)
            {
                HandleCommand(command);
            }

            _ = PostMessage(_hwnd, WmNull, UIntPtr.Zero, IntPtr.Zero);
            ReturnFocusToNotificationArea();
        }
        finally
        {
            _ = DestroyMenu(menu);
        }
    }

    private void AppendRulesSubmenu(IntPtr parentMenu)
    {
        if (_rules.Count == 0)
        {
            return;
        }

        IntPtr rulesMenu = CreatePopupMenu();
        if (rulesMenu == IntPtr.Zero)
        {
            return;
        }

        for (int index = 0; index < _rules.Count; index++)
        {
            TrayRuleItem rule = _rules[index];
            int commandId = RuleCommandIdStart + index;
            _ruleCommandMap[commandId] = rule.RuleId;

            _ = AppendMenu(rulesMenu, MfString, new UIntPtr((uint)commandId), CreateRuleMenuText(rule));
        }

        _ = AppendMenu(parentMenu, MfSeparator, UIntPtr.Zero, null);
        if (!AppendMenu(
            parentMenu,
            MfPopup,
            new UIntPtr(unchecked((ulong)rulesMenu.ToInt64())),
            LocalizedResources.GetString("Tray.Menu.RulesToggle")))
        {
            _ = DestroyMenu(rulesMenu);
        }
    }

    private void AddIcon()
    {
        NotifyIconData data = CreateIconData();
        if (!ShellNotifyIcon(NimAdd, ref data))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to add notification area icon.");
        }

        data.VersionOrTimeout = NotifyIconVersion4;
        _isNotifyIconVersion4Enabled = ShellNotifyIcon(NimSetVersion, ref data);
    }

    private void ModifyIcon()
    {
        if (_isDisposed)
        {
            return;
        }

        NotifyIconData data = CreateIconData();
        _ = ShellNotifyIcon(NimModify, ref data);
    }

    private void DeleteIcon()
    {
        NotifyIconData data = CreateIconData();
        _ = ShellNotifyIcon(NimDelete, ref data);
    }

    private void ReturnFocusToNotificationArea()
    {
        NotifyIconData data = CreateIconData();
        _ = ShellNotifyIcon(NimSetFocus, ref data);
    }

    private NotifyIconData CreateIconData()
    {
        int size = Marshal.SizeOf<NotifyIconData>();
        string tip = CreateStatusTip();
        return new NotifyIconData
        {
            Size = size,
            WindowHandle = _hwnd,
            Id = TrayIconId,
            Flags = NifMessage | NifIcon | NifTip | NifShowTip,
            CallbackMessage = WmUserTray,
            Icon = _icon,
            Tip = tip,
            Info = string.Empty,
            InfoTitle = string.Empty
        };
    }

    private string CreateStatusTip()
    {
        int enabledRuleCount = 0;
        foreach (TrayRuleItem rule in _rules)
        {
            if (rule.IsEnabled)
            {
                enabledRuleCount++;
            }
        }

        string state = _isProtectionEnabled
            ? LocalizedResources.GetString("Tray.State.Protecting")
            : LocalizedResources.GetString("Tray.State.Stopped");
        string tip = LocalizedResources.Format(
            "Tray.StatusTipFormat",
            state,
            _protectedRuleCount,
            enabledRuleCount,
            _rules.Count,
            _trackedWindowCount,
            _overlayCount);
        if (tip.Length <= MaxTipLength)
        {
            return tip;
        }

        return tip[..MaxTipLength];
    }

    private static string EscapeMenuText(string text)
    {
        string value = string.IsNullOrWhiteSpace(text)
            ? LocalizedResources.GetString("Tray.UnnamedRule")
            : text.Trim();
        if (value.Length > 80)
        {
            value = value[..77] + "...";
        }

        return value.Replace("&", "&&", StringComparison.Ordinal);
    }

    private static string CreateRuleMenuText(TrayRuleItem rule)
    {
        string checkbox = rule.IsEnabled ? "☑" : "☐";
        return $"{checkbox} {EscapeMenuText(rule.DisplayName)}";
    }

    private static int GetLowWord(IntPtr value)
    {
        return unchecked((int)(value.ToInt64() & 0xFFFF));
    }

    private static int GetSignedLowWord(UIntPtr value)
    {
        return unchecked((short)(value.ToUInt64() & 0xFFFF));
    }

    private static int GetSignedHighWord(UIntPtr value)
    {
        return unchecked((short)((value.ToUInt64() >> 16) & 0xFFFF));
    }

    private static Point GetPointFromWParam(UIntPtr value)
    {
        return new Point
        {
            X = GetSignedLowWord(value),
            Y = GetSignedHighWord(value)
        };
    }

    private static Point GetCurrentCursorPoint()
    {
        _ = GetCursorPos(out Point point);
        return point;
    }

    private static IntPtr CreateTrayIcon()
    {
        byte[] pixels = new byte[IconSize * IconSize * 4];
        FillRect(pixels, 3, 5, 26, 18, 30, 41, 59);
        FillRect(pixels, 5, 7, 22, 14, 20, 184, 166);
        FillRect(pixels, 7, 9, 18, 10, 15, 118, 110);
        FillRect(pixels, 14, 23, 4, 4, 203, 213, 225);
        FillRect(pixels, 10, 27, 12, 3, 203, 213, 225);

        FillRect(pixels, 18, 18, 10, 8, 76, 175, 80);
        FillRect(pixels, 19, 19, 8, 1, 240, 253, 244);
        FillRect(pixels, 19, 25, 8, 1, 240, 253, 244);
        FillRect(pixels, 18, 19, 1, 6, 240, 253, 244);
        FillRect(pixels, 27, 19, 1, 6, 240, 253, 244);
        FillRect(pixels, 20, 15, 2, 4, 240, 253, 244);
        FillRect(pixels, 24, 15, 2, 4, 240, 253, 244);
        FillRect(pixels, 21, 14, 4, 2, 240, 253, 244);
        FillRect(pixels, 22, 21, 2, 3, 19, 78, 74);

        BitmapInfo bitmapInfo = new()
        {
            Header = new BitmapInfoHeader
            {
                Size = Marshal.SizeOf<BitmapInfoHeader>(),
                Width = IconSize,
                Height = -IconSize,
                Planes = 1,
                BitCount = 32,
                Compression = 0,
                SizeImage = pixels.Length
            }
        };

        IntPtr colorBitmap = CreateDIBSection(IntPtr.Zero, ref bitmapInfo, 0, out IntPtr bits, IntPtr.Zero, 0);
        if (colorBitmap == IntPtr.Zero || bits == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        int maskStride = ((IconSize + 31) / 32) * 4;
        byte[] mask = new byte[maskStride * IconSize];
        IntPtr maskBitmap = IntPtr.Zero;
        try
        {
            Marshal.Copy(pixels, 0, bits, pixels.Length);
            maskBitmap = CreateBitmap(IconSize, IconSize, 1, 1, mask);
            if (maskBitmap == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }

            IconInfo iconInfo = new()
            {
                IsIcon = true,
                ColorBitmap = colorBitmap,
                MaskBitmap = maskBitmap
            };

            return CreateIconIndirect(ref iconInfo);
        }
        finally
        {
            _ = DeleteObject(colorBitmap);
            if (maskBitmap != IntPtr.Zero)
            {
                _ = DeleteObject(maskBitmap);
            }
        }
    }

    private static void FillRect(byte[] pixels, int x, int y, int width, int height, byte red, byte green, byte blue)
    {
        for (int row = y; row < y + height; row++)
        {
            for (int column = x; column < x + width; column++)
            {
                SetPixel(pixels, column, row, red, green, blue, 255);
            }
        }
    }

    private static void SetPixel(byte[] pixels, int x, int y, byte red, byte green, byte blue, byte alpha)
    {
        if (x < 0 || x >= IconSize || y < 0 || y >= IconSize)
        {
            return;
        }

        int offset = ((y * IconSize) + x) * 4;
        pixels[offset] = blue;
        pixels[offset + 1] = green;
        pixels[offset + 2] = red;
        pixels[offset + 3] = alpha;
    }

    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIcon", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShellNotifyIcon(int message, ref NotifyIconData data);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr LoadIcon(IntPtr instance, IntPtr iconName);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreateIconIndirect(ref IconInfo iconInfo);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateDIBSection(
        IntPtr deviceContext,
        ref BitmapInfo bitmapInfo,
        uint usage,
        out IntPtr bits,
        IntPtr section,
        uint offset);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateBitmap(int width, int height, uint planes, uint bitCount, byte[] bits);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr value);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr newItemId, string? newItem);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hwnd, int message, UIntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr hwnd, IntPtr rect);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int Size;
        public IntPtr WindowHandle;
        public int Id;
        public int Flags;
        public int CallbackMessage;
        public IntPtr Icon;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Tip;

        public int State;
        public int StateMask;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string Info;

        public int VersionOrTimeout;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string InfoTitle;

        public int InfoFlags;
        public Guid GuidItem;
        public IntPtr BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;

        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        public uint Colors;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public int SizeImage;
        public int XPixelsPerMeter;
        public int YPixelsPerMeter;
        public uint ColorsUsed;
        public uint ColorsImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool IsIcon;

        public int XHotspot;
        public int YHotspot;
        public IntPtr MaskBitmap;
        public IntPtr ColorBitmap;
    }

    private sealed record TrayRuleItem(string RuleId, string DisplayName, bool IsEnabled);
}


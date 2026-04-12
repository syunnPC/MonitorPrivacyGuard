using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace MonitorPrivacyGuard.Services;

public sealed class NotificationAreaService : IDisposable
{
    private const string WindowClassName = "MonitorPrivacyGuard.NotificationAreaWindow";
    private const int TrayIconId = 1;
    private const int WmUserTray = 0x0400 + 47;
    private const int WmCommand = 0x0111;
    private const int WmRButtonUp = 0x0205;
    private const int WmLButtonDblClk = 0x0203;
    private const int ShowCommandId = 1001;
    private const int ToggleCommandId = 1002;
    private const int ExitCommandId = 1003;

    private static readonly ShellNativeMethods.WindowProc s_windowProc = WindowProc;
    private static readonly ConcurrentDictionary<IntPtr, NotificationAreaService> s_instances = [];
    private static bool s_isClassRegistered;

    private readonly IntPtr _hwnd;
    private readonly IntPtr _icon;
    private bool _isDisposed;
    private bool _isProtectionEnabled = true;

    public NotificationAreaService()
    {
        EnsureClassRegistered();
        _icon = LoadIcon(IntPtr.Zero, new IntPtr(32518));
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

    public event EventHandler? ExitRequested;

    public void SetProtectionEnabled(bool isEnabled)
    {
        _isProtectionEnabled = isEnabled;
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
            int mouseMessage = lParam.ToInt32();
            if (mouseMessage == WmLButtonDblClk)
            {
                service.ShowRequested?.Invoke(service, EventArgs.Empty);
                return IntPtr.Zero;
            }

            if (mouseMessage == WmRButtonUp)
            {
                service.ShowContextMenu();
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
        }
    }

    private void ShowContextMenu()
    {
        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero)
        {
            return;
        }

        try
        {
            _ = AppendMenu(menu, 0, ShowCommandId, "設定を表示");
            _ = AppendMenu(menu, 0, ToggleCommandId, _isProtectionEnabled ? "一時停止" : "再開");
            _ = AppendMenu(menu, 0x0800, 0, null);
            _ = AppendMenu(menu, 0, ExitCommandId, "終了");

            _ = GetCursorPos(out Point point);
            _ = SetForegroundWindow(_hwnd);
            int command = TrackPopupMenu(menu, 0x0100, point.X, point.Y, 0, _hwnd, IntPtr.Zero);
            if (command != 0)
            {
                HandleCommand(command);
            }
        }
        finally
        {
            _ = DestroyMenu(menu);
        }
    }

    private void AddIcon()
    {
        NotifyIconData data = CreateIconData();
        if (!Shell_NotifyIcon(0, ref data))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to add notification area icon.");
        }

        data.VersionOrTimeout = 4;
        _ = Shell_NotifyIcon(4, ref data);
    }

    private void ModifyIcon()
    {
        if (_isDisposed)
        {
            return;
        }

        NotifyIconData data = CreateIconData();
        _ = Shell_NotifyIcon(1, ref data);
    }

    private void DeleteIcon()
    {
        NotifyIconData data = CreateIconData();
        _ = Shell_NotifyIcon(2, ref data);
    }

    private NotifyIconData CreateIconData()
    {
        return new NotifyIconData
        {
            Size = Marshal.SizeOf<NotifyIconData>(),
            WindowHandle = _hwnd,
            Id = TrayIconId,
            Flags = 0x00000001 | 0x00000002 | 0x00000004,
            CallbackMessage = WmUserTray,
            Icon = _icon,
            Tip = _isProtectionEnabled ? "Monitor Privacy Guard - 保護中" : "Monitor Privacy Guard - 停止中",
            Info = string.Empty,
            InfoTitle = string.Empty
        };
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIcon(int message, ref NotifyIconData data);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr LoadIcon(IntPtr instance, IntPtr iconName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenu(IntPtr menu, uint flags, int newItemId, string? newItem);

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
}

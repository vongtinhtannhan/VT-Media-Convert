using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace VTMediaConvert.Services;

/// <summary>
/// Notification-area icon (Shell_NotifyIcon) without WinForms. Balloon tips are shown by
/// Windows 10/11 as regular toast notifications. All members must be used on the UI thread.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private const int WmApp = 0x8000;
    private const int CallbackMessage = WmApp + 0x31;
    private const int NimAdd = 0, NimModify = 1, NimDelete = 2, NimSetVersion = 4;
    private const int NifMessage = 0x1, NifIcon = 0x2, NifTip = 0x4, NifInfo = 0x10, NifShowTip = 0x80;
    private const int NiifInfo = 0x1, NiifWarning = 0x2, NiifUser = 0x4, NiifLargeIcon = 0x20;
    private const int NotifyIconVersion4 = 4;
    private const int WmLButtonUp = 0x0202, WmRButtonUp = 0x0205, WmContextMenu = 0x007B, NinBalloonUserClick = 0x0405, NinSelect = 0x0400;
    private const uint MenuOpen = 1, MenuExit = 2;

    private readonly HwndSource _window;
    private readonly IntPtr _icon;
    private bool _added;
    private bool _disposed;

    /// <summary>Raised when the user clicks the icon, picks "Mở" or clicks a notification.</summary>
    public event Action? OpenRequested;
    public event Action? ExitRequested;

    public TrayIconService(string tooltip)
    {
        _window = new HwndSource(new HwndSourceParameters("VTMediaConvertTray") { Width = 0, Height = 0, WindowStyle = 0 });
        _window.AddHook(WndProc);
        _icon = ExtractIcon(IntPtr.Zero, Environment.ProcessPath ?? string.Empty, 0);
        Tooltip = tooltip;
    }

    public string Tooltip { get; set; }
    public bool IsVisible => _added;

    public void Show()
    {
        if (_added || _disposed) return;
        var data = CreateData(NifMessage | NifIcon | NifTip | NifShowTip);
        if (!ShellNotifyIcon(NimAdd, ref data))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Không thêm được biểu tượng vào khay hệ thống.");
        data.uVersionOrTimeout = NotifyIconVersion4;
        ShellNotifyIcon(NimSetVersion, ref data);
        _added = true;
    }

    public void Hide()
    {
        if (!_added) return;
        var data = CreateData(0);
        ShellNotifyIcon(NimDelete, ref data);
        _added = false;
    }

    /// <summary>Shows a Windows notification. Adds the icon temporarily if it is not visible.</summary>
    public void Notify(string title, string message, bool warning = false)
    {
        if (_disposed) return;
        Show();
        var data = CreateData(NifInfo);
        data.szInfoTitle = Truncate(title, 63);
        data.szInfo = Truncate(message, 255);
        data.dwInfoFlags = (warning ? NiifWarning : NiifUser | NiifLargeIcon);
        if (!warning && _icon == IntPtr.Zero) data.dwInfoFlags = NiifInfo;
        data.hBalloonIcon = _icon;
        ShellNotifyIcon(NimModify, ref data);
    }

    private NotifyIconData CreateData(int flags) => new()
    {
        cbSize = Marshal.SizeOf<NotifyIconData>(),
        hWnd = _window.Handle,
        uID = 1,
        uFlags = flags,
        uCallbackMessage = CallbackMessage,
        hIcon = _icon,
        szTip = Truncate(Tooltip, 127),
        szInfo = string.Empty,
        szInfoTitle = string.Empty
    };

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != CallbackMessage) return IntPtr.Zero;
        int eventCode = (int)(lParam.ToInt64() & 0xFFFF); // NOTIFYICON_VERSION_4: event in LOWORD(lParam)
        switch (eventCode)
        {
            case WmLButtonUp or NinSelect or NinBalloonUserClick:
                OpenRequested?.Invoke();
                handled = true;
                break;
            case WmRButtonUp or WmContextMenu:
                ShowMenu();
                handled = true;
                break;
        }
        return IntPtr.Zero;
    }

    private void ShowMenu()
    {
        IntPtr menu = CreatePopupMenu();
        try
        {
            AppendMenu(menu, 0, MenuOpen, "Mở VT Media Convert");
            AppendMenu(menu, 0x800 /* MF_SEPARATOR */, 0, null);
            AppendMenu(menu, 0, MenuExit, "Thoát");
            GetCursorPos(out var point);
            SetForegroundWindow(_window.Handle); // Required so the menu closes when clicking elsewhere.
            uint command = TrackPopupMenu(menu, 0x0100 /* TPM_RETURNCMD */ | 0x0002 /* TPM_RIGHTBUTTON */, point.X, point.Y, 0, _window.Handle, IntPtr.Zero);
            if (command == MenuOpen) OpenRequested?.Invoke();
            else if (command == MenuExit) ExitRequested?.Invoke();
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        Hide();
        _disposed = true;
        _window.RemoveHook(WndProc);
        _window.Dispose();
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState;
        public int dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uVersionOrTimeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X; public int Y; }

    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ShellNotifyIcon(int message, ref NotifyIconData data);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr ExtractIcon(IntPtr instance, string path, int index);

    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(IntPtr menu, uint flags, uint id, string? text);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr hwnd, IntPtr rect);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
}

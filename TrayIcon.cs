using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;

namespace UpRoot.Services;

/// <summary>
/// Notification-area icon built directly on Shell_NotifyIcon (no WinForms), with a WPF context menu
/// (so it uses the app's dark style) and balloon notifications.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const int WM_APP_TRAY = 0x8000 + 1;   // WM_APP + 1
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CONTEXTMENU = 0x007B;

    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4, NIF_INFO = 0x10;
    private const uint NIIF_INFO = 0x1, NIIF_USER = 0x4;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string file, int index, IntPtr[]? large, IntPtr[]? small, uint count);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr h);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private readonly HwndSource _host;
    private IntPtr _icon;
    private readonly uint _taskbarCreated;
    private string _tip;
    private bool _added;

    public ContextMenu? Menu { get; set; }
    public event Action? DoubleClick;

    public TrayIcon(string tip)
    {
        _tip = tip;
        _host = new HwndSource(new HwndSourceParameters("UpRootTray")
        {
            Width = 0, Height = 0, WindowStyle = 0, PositionX = -32000, PositionY = -32000
        });
        _host.AddHook(WndProc);
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");

        _icon = ExeIcon();

        Add();
    }

    private NOTIFYICONDATA Data(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _host.Handle,
        uID = 1,
        uFlags = flags,
        uCallbackMessage = WM_APP_TRAY,
        hIcon = _icon,
        szTip = Truncate(_tip, 127),
        szInfo = "",
        szInfoTitle = ""
    };

    private void Add()
    {
        var d = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP);
        _added = Shell_NotifyIcon(NIM_ADD, ref d);
    }

    public void SetTip(string tip)
    {
        _tip = tip;
        if (!_added) return;
        var d = Data(NIF_TIP);
        Shell_NotifyIcon(NIM_MODIFY, ref d);
    }

    /// <summary>The program's own (mint) small icon, or IntPtr.Zero. The caller owns the handle.</summary>
    public static IntPtr ExeIcon()
    {
        var small = new IntPtr[1];
        var exe = Environment.ProcessPath ?? "";
        return exe != "" && ExtractIconEx(exe, 0, null, small, 1) > 0 ? small[0] : IntPtr.Zero;
    }

    /// <summary>Replaces the icon (theme colour). Takes ownership of the handle.</summary>
    public void SetIcon(IntPtr icon)
    {
        if (icon == IntPtr.Zero) return;
        var old = _icon;
        _icon = icon;
        if (_added)
        {
            var d = Data(NIF_ICON);
            Shell_NotifyIcon(NIM_MODIFY, ref d);
        }
        if (old != IntPtr.Zero) DestroyIcon(old);
    }

    /// <summary>Shows a Windows notification next to the icon.</summary>
    public void ShowBalloon(string title, string text)
    {
        if (!_added) return;
        var d = Data(NIF_INFO);
        d.szInfoTitle = Truncate(title, 63);
        d.szInfo = Truncate(text, 255);
        d.dwInfoFlags = _icon != IntPtr.Zero ? NIIF_USER : NIIF_INFO;
        d.hBalloonIcon = _icon;
        Shell_NotifyIcon(NIM_MODIFY, ref d);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_APP_TRAY)
        {
            int ev = (int)((long)lParam & 0xFFFF);
            if (ev == WM_LBUTTONDBLCLK) DoubleClick?.Invoke();
            else if (ev is WM_RBUTTONUP or WM_CONTEXTMENU) OpenMenu();
            handled = true;
        }
        else if (_taskbarCreated != 0 && msg == (int)_taskbarCreated)
        {
            Add();   // Explorer restarted — put the icon back
        }
        return IntPtr.Zero;
    }

    private void OpenMenu()
    {
        if (Menu == null) return;
        SetForegroundWindow(_host.Handle);   // lets the menu close when the user clicks elsewhere
        Menu.Placement = PlacementMode.MousePoint;
        Menu.IsOpen = true;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    public void Dispose()
    {
        if (_added)
        {
            var d = Data(0);
            Shell_NotifyIcon(NIM_DELETE, ref d);
            _added = false;
        }
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
        _host.RemoveHook(WndProc);
        _host.Dispose();
    }
}

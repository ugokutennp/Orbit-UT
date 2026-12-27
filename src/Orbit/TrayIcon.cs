using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Orbit;

/// <summary>One notification icon per WinUI window. Call on the window's UI thread.</summary>
internal sealed class TrayIcon : IDisposable
{
    private const uint Add = 0, Modify = 1, Delete = 2, SetFocus = 3, SetVersion = 4;
    private const uint Message = 1, Icon = 2, Tip = 4, ShowTip = 0x80;
    private const uint DestroyWindow = 0x0082; // WM_NCDESTROY
    private const int LeftUp = 0x202, RightUp = 0x205, ContextMenu = 0x7B;
    private const int Select = 0x400, KeySelect = 0x401;
    private const uint OpenCommand = 1, ExitCommand = 2, Separator = 0x800;
    private const uint RightButton = 0x02, RightAlign = 0x08, BottomAlign = 0x20;
    private const uint NoNotify = 0x80, ReturnCommand = 0x100;

    // The native callback must survive GC even during window teardown. Never pass
    // managed object addresses through window messages.
    private static readonly SubclassProc WindowProc = HandleMessage;
    private static readonly ConcurrentDictionary<nint, TrayIcon> Windows = new();
    private static readonly uint ClickMessage = RegisterWindowMessageW("Orbit.Tracker.Tray.7E64DCE6");
    private static readonly uint ExplorerStarted = RegisterWindowMessageW("TaskbarCreated");

    private readonly Action _restore;
    private readonly Action _exit;
    private NotifyIconData _data;
    private bool _attached;
    private bool _visible;
    private bool _version4;
    private bool _menuOpen;
    internal bool PowerOffOnExit { get; set; }
    private bool _disposed;

    public TrayIcon(nint hwnd, Action show, Action exit)
    {
        _restore = show;
        _exit = exit;
        _data = new NotifyIconData
        {
            Size = (uint)Marshal.SizeOf<NotifyIconData>(),
            Window = hwnd,
            Id = 1,
            Flags = Message | Icon | Tip | ShowTip,
            Callback = ClickMessage,
            Tooltip = "Orbit UT",
            Version = 4
        };
    }

    // Only hide the actual window if Show has succeeded.
    public bool Show(string tooltip)
    {
        if (_disposed || _data.Window == 0 || ClickMessage == 0 || ExplorerStarted == 0)
            return false;

        if (!_attached)
        {
            if (!Windows.TryAdd(_data.Window, this)) return false;
            _attached = SetWindowSubclass(_data.Window, WindowProc, 1, 0);
            if (!_attached)
            {
                Windows.TryRemove(_data.Window, out _);
                return false;
            }
        }

        if (_data.IconHandle == 0)
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Orbit.ico");
            _data.IconHandle = LoadImageW(0, path, 1 /* IMAGE_ICON */,
                GetSystemMetrics(49), GetSystemMetrics(50), 0x10 /* LR_LOADFROMFILE */);
            if (_data.IconHandle == 0) return false;
        }
        _data.Tooltip = tooltip.Length > 127 ? tooltip[..127] : tooltip;
        if (_visible && Shell_NotifyIconW(Modify, ref _data)) return true;
        _visible = Shell_NotifyIconW(Add, ref _data);
        _version4 = _visible && Shell_NotifyIconW(SetVersion, ref _data);
        return _visible;
    }

    public void Hide()
    {
        if (!_visible) return;
        _visible = false;
        Shell_NotifyIconW(Delete, ref _data);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_attached)
        {
            Windows.TryRemove(_data.Window, out _);
            RemoveWindowSubclass(_data.Window, WindowProc, 1);
        }
        Hide();
        if (_data.IconHandle != 0) DestroyIcon(_data.IconHandle);
        _data.IconHandle = 0;
    }

    private void OnNotification(nuint wParam, nint lParam)
    {
        if (!_visible || _menuOpen || _disposed) return;
        uint iconId = _version4 ? (uint)((lParam >> 16) & 0xffff) : (uint)wParam;
        if (iconId != _data.Id) return;
        int action = (int)(lParam & 0xffff);

        uint command;
        if (action is LeftUp or Select or KeySelect)
            command = OpenCommand;
        // Version 4 supplies WM_CONTEXTMENU for both mouse and keyboard.
        // Handling WM_RBUTTONUP as well can reopen a just-dismissed menu.
        else if (action == ContextMenu || (!_version4 && action == RightUp))
            command = ShowMenu(wParam);
        else return;

        // TrackPopupMenuEx runs a nested message loop. The window may have
        // been restored or destroyed while the menu was on screen.
        if (!_visible || _disposed || command is not (OpenCommand or ExitCommand)) return;
        Hide();
        if (command == OpenCommand) _restore();
        else _exit();
    }

    private uint ShowMenu(nuint wParam)
    {
        var hwnd = _data.Window;
        nint menu = CreatePopupMenu();
        if (menu == 0) return 0;
        _menuOpen = true;
        uint command = 0;
        try
        {
            if (!AppendMenuW(menu, 0, OpenCommand, "&Open Orbit UT") ||
                !AppendMenuW(menu, Separator, 0, null) ||
                !AppendMenuW(menu, 0, ExitCommand, PowerOffOnExit
                    ? "&Exit Orbit UT and power off all connected trackers" : "&Exit Orbit UT"))
                return 0;

            // Signed coordinates support displays to the left of or above the primary.
            int x = unchecked((short)wParam), y = unchecked((short)(wParam >> 16));
            if (!_version4 || (x == -1 && y == -1))
            {
                var id = new IconIdentifier
                {
                    Size = (uint)Marshal.SizeOf<IconIdentifier>(), Window = hwnd, Id = _data.Id
                };
                if (_version4 && Shell_NotifyIconGetRect(ref id, out var rect) == 0)
                {
                    x = (rect.Left + rect.Right) / 2;
                    y = rect.Top;
                }
                else if (GetCursorPos(out var cursor)) { x = cursor.X; y = cursor.Y; }
                else return 0;
            }

            uint flags = RightButton | BottomAlign | NoNotify | ReturnCommand;
            if (GetSystemMetrics(40 /* SM_MENUDROPALIGNMENT */) != 0) flags |= RightAlign;
            SetForegroundWindow(hwnd);
            command = TrackPopupMenuEx(menu, flags, x, y, hwnd, 0);
            return command;
        }
        finally
        {
            DestroyMenu(menu);
            if (!_disposed)
            {
                // Allow click-away dismissal and return keyboard focus on Escape.
                PostMessageW(hwnd, 0 /* WM_NULL */, 0, 0);
                if (command == 0 && _visible) Shell_NotifyIconW(SetFocus, ref _data);
            }
            _menuOpen = false;
        }
    }

    private static nint HandleMessage(nint hwnd, uint message, nuint wParam, nint lParam,
        nuint subclassId, nuint reference)
    {
        try
        {
            if (Windows.TryGetValue(hwnd, out var tray))
            {
                if (message == DestroyWindow) tray.Dispose();
                else if (message == ExplorerStarted && tray._visible)
                {
                    // If Explorer can't restore the icon, don't strand a hidden window.
                    if (!tray.Show(tray._data.Tooltip)) tray._restore();
                }
                else if (message == ClickMessage)
                {
                    tray.OnNotification(wParam, lParam);
                    return 0;
                }
            }
        }
        catch (Exception error)
        {
            // Don't unwind a managed exception across a native window procedure.
            System.Diagnostics.Debug.WriteLine(error);
        }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconIdentifier
    {
        public uint Size;
        public nint Window;
        public uint Id;
        public Guid GuidItem;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, Callback;
        public nint IconHandle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tooltip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string? Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string? InfoTitle;
        public uint InfoFlags;
        public Guid GuidItem;
        public nint BalloonIcon;
    }

    private delegate nint SubclassProc(nint hwnd, uint message, nuint wParam, nint lParam,
        nuint subclassId, nuint reference);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern bool SetWindowSubclass(nint hwnd, SubclassProc callback, nuint id, nuint reference);
    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc callback, nuint id);
    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint RegisterWindowMessageW(string message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint LoadImageW(nint instance, string path, uint type, int width, int height, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool AppendMenuW(nint menu, uint flags, nuint id, string? text);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint hwnd, nint parameters);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool PostMessageW(nint hwnd, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetCursorPos(out Point point);
    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int Shell_NotifyIconGetRect(ref IconIdentifier identifier, out Rect rect);
    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern bool Shell_NotifyIconW(uint command, ref NotifyIconData data);
}

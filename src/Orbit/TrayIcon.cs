using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Orbit;

/// <summary>One notification icon per WinUI window. Call on the window's UI thread.</summary>
internal sealed class TrayIcon : IDisposable
{
    private const uint Add = 0, Modify = 1, Delete = 2, SetVersion = 4;
    private const uint Message = 1, Icon = 2, Tip = 4, ShowTip = 0x80;
    private const uint DestroyWindow = 0x0082; // WM_NCDESTROY
    private const int LeftUp = 0x202, RightUp = 0x205, ContextMenu = 0x7B;
    private const int Select = 0x400, KeySelect = 0x401;

    // The native callback must survive GC even during window teardown. Never pass
    // managed object addresses through window messages.
    private static readonly SubclassProc WindowProc = HandleMessage;
    private static readonly ConcurrentDictionary<nint, TrayIcon> Windows = new();
    private static readonly uint ClickMessage = RegisterWindowMessageW("Orbit.Tracker.Tray.7E64DCE6");
    private static readonly uint ExplorerStarted = RegisterWindowMessageW("TaskbarCreated");

    private readonly Action _restore;
    private NotifyIconData _data;
    private bool _attached;
    private bool _visible;
    private bool _disposed;

    public TrayIcon(nint hwnd, Action restore)
    {
        _restore = restore;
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
        if (_visible) Shell_NotifyIconW(SetVersion, ref _data);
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
                    int action = (int)(lParam & 0xffff);
                    if (tray._visible && action is LeftUp or RightUp or ContextMenu or Select or KeySelect)
                    {
                        tray._restore();
                        tray.Hide();
                    }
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
    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern bool Shell_NotifyIconW(uint command, ref NotifyIconData data);
}

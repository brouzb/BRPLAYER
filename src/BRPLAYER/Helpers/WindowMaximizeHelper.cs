using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace BRPLAYER.Helpers;

/// <summary>
/// Hooks Win32 WM_GETMINMAXINFO so borderless WPF windows (WindowStyle="None")
/// maximize strictly inside the active monitor's WorkArea (never going behind the
/// Windows Taskbar), while still covering the full monitor when in true Fullscreen mode.
/// Supports multi-monitor setups, any DPI scaling, and any Taskbar edge/auto-hide state.
/// </summary>
public sealed class WindowMaximizeHelper
{
    private const int WM_GETMINMAXINFO = 0x0024;
    private const int WM_SYSCOMMAND = 0x0112;
    private const int SC_KEYMENU = 0xF100;
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    private const uint ABM_GETSTATE = 0x00000004;
    private const long ABS_AUTOHIDE = 0x00000001;

    private readonly Window _window;
    private readonly Func<bool> _isFullscreenProvider;
    private HwndSource? _hwndSource;
    private bool _attached;

    public WindowMaximizeHelper(Window window, Func<bool> isFullscreenProvider)
    {
        _window = window;
        _isFullscreenProvider = isFullscreenProvider;
    }

    public void Attach()
    {
        if (_attached) return;
        IntPtr hwnd = new WindowInteropHelper(_window).Handle;
        if (hwnd == IntPtr.Zero) return;

        _hwndSource = HwndSource.FromHwnd(hwnd);
        if (_hwndSource is null) return;

        _hwndSource.AddHook(WndProcHook);
        _attached = true;
    }

    public void Detach()
    {
        if (!_attached) return;
        _attached = false;
        _hwndSource?.RemoveHook(WndProcHook);
        _hwndSource = null;
    }

    /// <summary>
    /// Keeps normal (unmaximized) window dimensions inside the current desktop work area
    /// so bottom transport controls never dip below the taskbar on smaller or scaled screens.
    /// </summary>
    public void ClampNormalWindowToWorkArea()
    {
        if (_window.WindowState != WindowState.Normal) return;

        Rect wa = SystemParameters.WorkArea;
        if (wa.Width <= 0 || wa.Height <= 0) return;

        if (_window.Height > wa.Height)
            _window.Height = wa.Height;
        if (_window.Width > wa.Width)
            _window.Width = wa.Width;

        if (_window.Top + _window.Height > wa.Bottom)
            _window.Top = Math.Max(wa.Top, wa.Bottom - _window.Height);
        if (_window.Left + _window.Width > wa.Right)
            _window.Left = Math.Max(wa.Left, wa.Right - _window.Width);
    }

    private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_SYSCOMMAND && _isFullscreenProvider() && ((wParam.ToInt64() & 0xFFF0) == SC_KEYMENU) && lParam == IntPtr.Zero)
        {
            handled = true;
            return IntPtr.Zero;
        }
        if (msg == WM_GETMINMAXINFO)
        {
            if (ApplyMinMaxInfo(hwnd, lParam))
                handled = true;
        }
        return IntPtr.Zero;
    }

    private bool ApplyMinMaxInfo(IntPtr hwnd, IntPtr lParam)
    {
        IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero) return false;

        var monitorInfo = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
            return false;

        RECT rcMon = monitorInfo.rcMonitor;
        RECT rcWork = monitorInfo.rcWork;
        var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);

        // Always clamp to active monitor WorkArea (rcWork) so bottom transport controls
        // NEVER go behind the Windows Taskbar in either Maximized or Fullscreen mode.
        int posX = rcWork.Left - rcMon.Left;
        int posY = rcWork.Top - rcMon.Top;
        int width = rcWork.Right - rcWork.Left;
        int height = rcWork.Bottom - rcWork.Top;

        if (width == (rcMon.Right - rcMon.Left) &&
            height == (rcMon.Bottom - rcMon.Top) &&
            IsTaskbarAutoHide())
        {
            height = Math.Max(200, height - 2);
        }

        mmi.ptMaxPosition.X = posX;
        mmi.ptMaxPosition.Y = posY;
        mmi.ptMaxSize.X = width;
        mmi.ptMaxSize.Y = height;

        mmi.ptMaxTrackSize.X = Math.Max(mmi.ptMaxTrackSize.X, mmi.ptMaxSize.X);
        mmi.ptMaxTrackSize.Y = Math.Max(mmi.ptMaxTrackSize.Y, mmi.ptMaxSize.Y);

        Marshal.StructureToPtr(mmi, lParam, fDeleteOld: true);
        return true;
    }

    private static bool IsTaskbarAutoHide()
    {
        try
        {
            var abd = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>() };
            IntPtr state = SHAppBarMessage(ABM_GETSTATE, ref abd);
            return (state.ToInt64() & ABS_AUTOHIDE) != 0;
        }
        catch
        {
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("shell32.dll")]
    private static extern IntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);
}



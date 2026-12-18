using BRPLAYER.Helpers;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;

namespace BRPLAYER.Controls;

/// <summary>
/// Hosts the native libmpv video rendering surface inside WPF with a solid dark
/// Apple background (#141416) and native WM_DROPFILES support so users can drag
/// folders or videos directly onto a playing video.
/// </summary>
public sealed class MpvVideoHost : HwndHost
{
    private const int WS_CHILD = 0x40000000;
    private const int WS_VISIBLE = 0x10000000;
    private const int WS_CLIPCHILDREN = 0x02000000;
    private const int WS_CLIPSIBLINGS = 0x04000000;
    private const int WM_ERASEBKGND = 0x0014;
    private const int WM_DROPFILES = 0x0233;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_LBUTTONUP = 0x0202;

    private IntPtr _hwnd = IntPtr.Zero;
    private IntPtr _darkBrush = IntPtr.Zero;

    public IntPtr VideoHandle => _hwnd;

    public event Action<IntPtr>? HandleCreated;
    public event Action<string[]>? FilesDropped;
    public event Action? VideoSurfaceClicked;
    public event Action? VideoSurfaceDoubleClicked;

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        // COLORREF is 0x00BBGGRR for #141416
        _darkBrush = CreateSolidBrush(0x00161414);

        _hwnd = CreateWindowExW(
            dwExStyle: 0,
            lpClassName: "STATIC",
            lpWindowName: string.Empty,
            dwStyle: WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | WS_CLIPSIBLINGS,
            x: 0, y: 0,
            nWidth: 640, nHeight: 360,
            hWndParent: hwndParent.Handle,
            hMenu: IntPtr.Zero,
            hInstance: IntPtr.Zero,
            lpParam: IntPtr.Zero);

        if (_hwnd != IntPtr.Zero)
        {
            DragDropHelper.AllowWin32DropMessages(_hwnd);
            HandleCreated?.Invoke(_hwnd);
        }

        return new HandleRef(this, _hwnd);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        if (hwnd.Handle != IntPtr.Zero)
            DestroyWindow(hwnd.Handle);

        if (_darkBrush != IntPtr.Zero)
        {
            DeleteObject(_darkBrush);
            _darkBrush = IntPtr.Zero;
        }
        _hwnd = IntPtr.Zero;
    }

    protected override IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WM_ERASEBKGND:
                if (_darkBrush != IntPtr.Zero && GetClientRect(hwnd, out var rect))
                {
                    FillRect(wParam, ref rect, _darkBrush);
                    handled = true;
                    return new IntPtr(1);
                }
                break;

            case WM_DROPFILES:
                string[] dropped = ExtractDroppedFiles(wParam);
                DragFinish(wParam);
                if (dropped.Length > 0)
                    FilesDropped?.Invoke(dropped);
                handled = true;
                return IntPtr.Zero;

            case WM_LBUTTONUP:
                VideoSurfaceClicked?.Invoke();
                break;

            case WM_LBUTTONDBLCLK:
                VideoSurfaceDoubleClicked?.Invoke();
                break;
        }

        return base.WndProc(hwnd, msg, wParam, lParam, ref handled);
    }

    private static string[] ExtractDroppedFiles(IntPtr hDrop)
    {
        uint count = DragQueryFileW(hDrop, 0xFFFFFFFF, null, 0);
        if (count == 0) return Array.Empty<string>();

        var paths = new List<string>((int)count);
        for (uint i = 0; i < count; i++)
        {
            uint len = DragQueryFileW(hDrop, i, null, 0);
            if (len == 0) continue;
            var sb = new StringBuilder((int)len + 1);
            DragQueryFileW(hDrop, i, sb, (uint)sb.Capacity);
            string path = sb.ToString();
            if (!string.IsNullOrWhiteSpace(path))
                paths.Add(path);
        }
        return paths.ToArray();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        int dwExStyle, string lpClassName, string lpWindowName, int dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hwnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern int FillRect(IntPtr hDC, ref RECT lprc, IntPtr hbr);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateSolidBrush(uint crColor);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("shell32.dll")]
    private static extern void DragAcceptFiles(IntPtr hWnd, [MarshalAs(UnmanagedType.Bool)] bool fAccept);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFileW(IntPtr hDrop, uint iFile, StringBuilder? lpszFile, uint cch);

    [DllImport("shell32.dll")]
    private static extern void DragFinish(IntPtr hDrop);
}


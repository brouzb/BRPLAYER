using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace BRPLAYER.Helpers;

/// <summary>
/// Universal Drag & Drop handler for BRPLAYER:
/// - In normal (Medium integrity) mode: handles WPF PreviewDragEnter/Over/Drop across
///   standard CF_HDROP (Explorer), FileNameW, and text/uri-list (modern file managers).
/// - In elevated (Administrator) mode: bypasses Windows UIPI via ChangeWindowMessageFilterEx
///   + Win32 WM_DROPFILES so dragging folders from standard Explorer still works seamlessly.
/// </summary>
public sealed class DragDropHelper
{
    public const string InternalPlaylistFormat = "BRPLAYER_PINNED_PLAYLIST";
    public const string InternalEpisodeFormat = "BRPLAYER_EPISODE_ITEM";

    private const uint WM_DROPFILES = 0x0233;
    private const uint WM_COPYDATA = 0x004A;
    private const uint WM_COPYGLOBALDATA = 0x0049;
    private const uint MSGFLT_ALLOW = 1;

    private readonly Window _window;
    private readonly Action<string[], Point?> _onFilesDropped;
    private readonly Action<bool, Point?> _onDragStateChanged;
    private HwndSource? _hwndSource;
    private bool _attached;

    public bool IsElevated { get; }

    public DragDropHelper(Window window, Action<string[]> onFilesDropped, Action<bool> onDragStateChanged)
        : this(window, (paths, _) => onFilesDropped(paths), (isOver, _) => onDragStateChanged(isOver))
    {
    }

    public DragDropHelper(Window window, Action<string[], Point?> onFilesDropped, Action<bool, Point?> onDragStateChanged)
    {
        _window = window;
        _onFilesDropped = onFilesDropped;
        _onDragStateChanged = onDragStateChanged;
        IsElevated = IsCurrentProcessElevated();
    }

    public static bool IsCurrentProcessElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static void AllowWin32DropMessages(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        ChangeWindowMessageFilterEx(hwnd, WM_DROPFILES, MSGFLT_ALLOW, IntPtr.Zero);
        ChangeWindowMessageFilterEx(hwnd, WM_COPYDATA, MSGFLT_ALLOW, IntPtr.Zero);
        ChangeWindowMessageFilterEx(hwnd, WM_COPYGLOBALDATA, MSGFLT_ALLOW, IntPtr.Zero);
        DragAcceptFiles(hwnd, true);
    }

    public void Attach()
    {
        if (_attached) return;
        _attached = true;

        IntPtr hwnd = new WindowInteropHelper(_window).Handle;
        if (IsElevated)
        {
            // When elevated, OLE RegisterDragDrop (AllowDrop=True) is silently blocked by Windows UIPI
            // and prevents WM_DROPFILES from firing. Use native WM_DROPFILES + UIPI message filter instead.
            _window.AllowDrop = false;
            if (hwnd != IntPtr.Zero)
            {
                AllowWin32DropMessages(hwnd);
                _hwndSource = HwndSource.FromHwnd(hwnd);
                _hwndSource?.AddHook(WndProcHook);
            }
        }
        else
        {
            _window.AllowDrop = true;
            _window.PreviewDragEnter += OnPreviewDragOver;
            _window.PreviewDragOver += OnPreviewDragOver;
            _window.PreviewDragLeave += OnPreviewDragLeave;
            _window.PreviewDrop += OnPreviewDrop;
        }
    }

    public void Detach()
    {
        if (!_attached) return;
        _attached = false;

        if (IsElevated)
        {
            _hwndSource?.RemoveHook(WndProcHook);
            _hwndSource = null;
        }
        else
        {
            _window.PreviewDragEnter -= OnPreviewDragOver;
            _window.PreviewDragOver -= OnPreviewDragOver;
            _window.PreviewDragLeave -= OnPreviewDragLeave;
            _window.PreviewDrop -= OnPreviewDrop;
        }
    }

    public static string[] ExtractPaths(IDataObject data)
    {
        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            string cleaned = raw.Trim().Trim('"');
            if (cleaned.StartsWith("file://", StringComparison.OrdinalIgnoreCase) &&
                Uri.TryCreate(cleaned, UriKind.Absolute, out var uri) && uri.IsFile)
            {
                cleaned = uri.LocalPath;
            }
            if ((Directory.Exists(cleaned) || File.Exists(cleaned)) && seen.Add(cleaned))
                results.Add(cleaned);
        }

        try
        {
            if (data.GetDataPresent(DataFormats.FileDrop, true) &&
                data.GetData(DataFormats.FileDrop, true) is string[] dropFiles)
            {
                foreach (string f in dropFiles) TryAdd(f);
            }
        }
        catch { }

        if (results.Count == 0)
        {
            try
            {
                if (data.GetDataPresent("FileNameW"))
                {
                    object? raw = data.GetData("FileNameW");
                    if (raw is string[] arr) foreach (string s in arr) TryAdd(s);
                    else if (raw is string single) TryAdd(single);
                }
            }
            catch { }
        }

        if (results.Count == 0)
        {
            foreach (string fmt in new[] { "text/uri-list", "UniformResourceLocatorW", DataFormats.UnicodeText })
            {
                try
                {
                    if (!data.GetDataPresent(fmt)) continue;
                    object? raw = data.GetData(fmt);
                    string? text = raw as string;
                    if (text is null && raw is MemoryStream ms)
                        text = Encoding.UTF8.GetString(ms.ToArray()).TrimEnd('\0');
                    if (string.IsNullOrWhiteSpace(text)) continue;

                    foreach (string line in text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (!line.StartsWith('#')) TryAdd(line);
                    }
                    if (results.Count > 0) break;
                }
                catch { }
            }
        }

        return results.ToArray();
    }

    private static bool CanAcceptData(IDataObject data)
    {
        try
        {
            if (data.GetDataPresent(DataFormats.FileDrop, true)) return true;
            if (data.GetDataPresent("FileNameW")) return true;
            if (data.GetDataPresent("text/uri-list")) return true;
            if (data.GetDataPresent("UniformResourceLocatorW")) return true;
            if (data.GetDataPresent(DataFormats.UnicodeText))
                return ExtractPaths(data).Length > 0;
        }
        catch { }
        return false;
    }

    private static bool IsInternalDrag(IDataObject data) =>
        data.GetDataPresent(InternalPlaylistFormat) || data.GetDataPresent(InternalEpisodeFormat);

    private void OnPreviewDragOver(object sender, DragEventArgs e)
    {
        if (IsInternalDrag(e.Data)) return;
        bool ok = CanAcceptData(e.Data);
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        _onDragStateChanged(ok, ok ? e.GetPosition(_window) : null);
    }

    private void OnPreviewDragLeave(object sender, DragEventArgs e)
    {
        if (IsInternalDrag(e.Data)) return;
        _onDragStateChanged(false, null);
    }

    private void OnPreviewDrop(object sender, DragEventArgs e)
    {
        if (IsInternalDrag(e.Data)) return;
        Point dropPt = e.GetPosition(_window);
        _onDragStateChanged(false, null);
        string[] paths = ExtractPaths(e.Data);
        if (paths.Length > 0)
        {
            e.Handled = true;
            _onFilesDropped(paths, dropPt);
        }
    }

    private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == (int)WM_DROPFILES)
        {
            Point? dropPt = TryGetWin32DropDipPoint(wParam);
            string[] paths = ExtractWin32DropFiles(wParam);
            DragFinish(wParam);
            if (paths.Length > 0)
                _window.Dispatcher.BeginInvoke(() => _onFilesDropped(paths, dropPt));
            handled = true;
            return IntPtr.Zero;
        }
        return IntPtr.Zero;
    }

    private Point? TryGetWin32DropDipPoint(IntPtr hDrop)
    {
        try
        {
            if (!DragQueryPoint(hDrop, out POINT pt))
                return null;
            var source = PresentationSource.FromVisual(_window);
            if (source?.CompositionTarget is not null)
                return source.CompositionTarget.TransformFromDevice.Transform(new Point(pt.X, pt.Y));
            return new Point(pt.X, pt.Y);
        }
        catch
        {
            return null;
        }
    }

    private static string[] ExtractWin32DropFiles(IntPtr hDrop)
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
            string p = sb.ToString();
            if (!string.IsNullOrWhiteSpace(p)) paths.Add(p);
        }
        return paths.ToArray();
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint message, uint action, IntPtr pChangeFilterStruct);

    [DllImport("shell32.dll")]
    private static extern void DragAcceptFiles(IntPtr hWnd, [MarshalAs(UnmanagedType.Bool)] bool fAccept);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFileW(IntPtr hDrop, uint iFile, StringBuilder? lpszFile, uint cch);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DragQueryPoint(IntPtr hDrop, out POINT lppt);

    [DllImport("shell32.dll")]
    private static extern void DragFinish(IntPtr hDrop);
}


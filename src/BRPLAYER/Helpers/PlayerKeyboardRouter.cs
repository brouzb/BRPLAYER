using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;

namespace BRPLAYER.Helpers;

public enum PlayerShortcutCommand
{
    FrameForward,
    FrameBackward,
    ToggleFullscreen,
    ExitFullscreen,
    PrevEpisode,
    NextEpisode,
    PrevChapter,
    NextChapter,
    SpeedUp,
    SpeedDown,
    SpeedReset,
    TogglePlayPause,
    SeekBack5,
    SeekForward5,
    VolumeUp,
    VolumeDown,
    ToggleMute
}

/// <summary>
/// Process-foreground-gated keyboard router using physical Win32 Virtual-Key codes.
/// Works identically on Persian and English keyboard layouts and even when focus is inside libmpv's HwndHost.
/// Keeps Speed (C/X/Z), Frame-Step (F/D), Playback, Chapter & Episode navigation reliable.
/// File deletion and Highlight/Skip/Note actions are strictly mouse/click-driven.
/// </summary>
public sealed class PlayerKeyboardRouter : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;
    private const uint LLKHF_INJECTED = 0x00000010;

    internal const int VK_RETURN = 0x0D;
    internal const int VK_SHIFT = 0x10;
    internal const int VK_CONTROL = 0x11;
    internal const int VK_MENU = 0x12;
    internal const int VK_ESCAPE = 0x1B;
    internal const int VK_SPACE = 0x20;
    internal const int VK_PRIOR = 0x21;
    internal const int VK_NEXT = 0x22;
    internal const int VK_LEFT = 0x25;
    internal const int VK_UP = 0x26;
    internal const int VK_RIGHT = 0x27;
    internal const int VK_DOWN = 0x28;
    internal const int VK_C = 0x43;
    internal const int VK_D = 0x44;
    internal const int VK_F = 0x46;
    internal const int VK_M = 0x4D;
    internal const int VK_X = 0x58;
    internal const int VK_Z = 0x5A;
    internal const int VK_LWIN = 0x5B;
    internal const int VK_RWIN = 0x5C;
    internal const int VK_F11 = 0x7A;
    internal const int VK_OEM_4 = 0xDB; // [
    internal const int VK_OEM_6 = 0xDD; // ]

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    private readonly Window _owner;
    private readonly Func<bool> _isFullscreenProvider;
    private readonly Action<PlayerShortcutCommand> _onCommand;

    private readonly HashSet<int> _pressedKeys = new();
    private readonly LowLevelKeyboardProc _hookDelegate;
    private IntPtr _ownerHwnd;
    private IntPtr _hookHandle;
    private bool _disposed;

    public PlayerKeyboardRouter(
        Window owner,
        Func<bool> isFullscreenProvider,
        Action<PlayerShortcutCommand> onCommand)
    {
        _owner = owner;
        _isFullscreenProvider = isFullscreenProvider;
        _onCommand = onCommand;
        _hookDelegate = HookCallback;
    }

    public bool IsAttached => _hookHandle != IntPtr.Zero;

    public void Attach()
    {
        if (_disposed || _hookHandle != IntPtr.Zero) return;
        _ownerHwnd = new WindowInteropHelper(_owner).Handle;
        if (_ownerHwnd == IntPtr.Zero) return;

        using var curProc = Process.GetCurrentProcess();
        using var curMod = curProc.MainModule;
        IntPtr hMod = curMod is not null ? GetModuleHandle(curMod.ModuleName) : IntPtr.Zero;
        _hookHandle = SetWindowsHookEx(WH_KEYBOARD_LL, _hookDelegate, hMod, 0);
    }

    public void Detach()
    {
        if (_hookHandle != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
        _pressedKeys.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Detach();
    }

    internal static PlayerShortcutCommand? MapPlainKey(int vk, bool isFirstPress, bool isFullscreen) => vk switch
    {
        VK_F => PlayerShortcutCommand.FrameForward,
        VK_D => PlayerShortcutCommand.FrameBackward,
        VK_F11 when isFirstPress => PlayerShortcutCommand.ToggleFullscreen,
        VK_ESCAPE when isFirstPress && isFullscreen => PlayerShortcutCommand.ExitFullscreen,
        VK_C => PlayerShortcutCommand.SpeedUp,
        VK_X => PlayerShortcutCommand.SpeedDown,
        VK_Z when isFirstPress => PlayerShortcutCommand.SpeedReset,
        VK_SPACE when isFirstPress => PlayerShortcutCommand.TogglePlayPause,
        VK_LEFT => PlayerShortcutCommand.SeekBack5,
        VK_RIGHT => PlayerShortcutCommand.SeekForward5,
        VK_UP => PlayerShortcutCommand.VolumeUp,
        VK_DOWN => PlayerShortcutCommand.VolumeDown,
        VK_M when isFirstPress => PlayerShortcutCommand.ToggleMute,
        VK_OEM_4 or VK_PRIOR => PlayerShortcutCommand.PrevChapter,
        VK_OEM_6 or VK_NEXT => PlayerShortcutCommand.NextChapter,
        _ => null
    };

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && !_disposed)
        {
            int msg = wParam.ToInt32();
            bool isDown = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
            bool isUp = msg == WM_KEYUP || msg == WM_SYSKEYUP;

            if (isDown || isUp)
            {
                var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                if ((info.flags & LLKHF_INJECTED) == 0)
                {
                    int vk = (int)info.vkCode;
                    if (isUp)
                    {
                        _pressedKeys.Remove(vk);
                    }
                    else if (IsOwnerForeground() && !IsTextInputFocused())
                    {
                        if (HandleForegroundKeyDown(vk))
                            return (IntPtr)1;
                    }
                }
            }
        }

        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private bool HandleForegroundKeyDown(int vk)
    {
        bool isFirstPress = _pressedKeys.Add(vk);

        bool winDown = IsKeyPressed(VK_LWIN) || IsKeyPressed(VK_RWIN);
        if (winDown) return false;

        bool ctrlDown = IsKeyPressed(VK_CONTROL);
        bool altDown = IsKeyPressed(VK_MENU);
        bool shiftDown = IsKeyPressed(VK_SHIFT);

        if (altDown && !ctrlDown && !shiftDown && vk == VK_RETURN)
        {
            if (isFirstPress) DispatchCommand(PlayerShortcutCommand.ToggleFullscreen);
            return true;
        }
        if (ctrlDown && !altDown && !shiftDown)
        {
            if (vk == VK_LEFT) { DispatchCommand(PlayerShortcutCommand.PrevEpisode); return true; }
            if (vk == VK_RIGHT) { DispatchCommand(PlayerShortcutCommand.NextEpisode); return true; }
            return false;
        }

        if (ctrlDown || altDown || shiftDown)
            return false;

        var cmd = MapPlainKey(vk, isFirstPress, _isFullscreenProvider());
        if (cmd.HasValue)
        {
            DispatchCommand(cmd.Value);
            return true;
        }

        if (!isFirstPress && vk is VK_F11 or VK_SPACE or VK_M or VK_Z)
            return true;

        return false;
    }

    private void DispatchCommand(PlayerShortcutCommand cmd) =>
        _owner.Dispatcher.BeginInvoke(() => _onCommand(cmd));

    private bool IsOwnerForeground()
    {
        if (_ownerHwnd == IntPtr.Zero || _owner.WindowState == WindowState.Minimized)
            return false;

        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        return fg == _ownerHwnd || IsChild(_ownerHwnd, fg);
    }

    private static bool IsTextInputFocused()
    {
        try { return Keyboard.FocusedElement is TextBoxBase; }
        catch { return false; }
    }

    private static bool IsKeyPressed(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsChild(IntPtr hWndParent, IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
}

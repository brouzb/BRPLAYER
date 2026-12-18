using System.Runtime.InteropServices;
using System.Text;

namespace BRPLAYER.Services;

internal enum MpvFormat
{
    None = 0,
    String = 1,
    OsdString = 2,
    Flag = 3,
    Int64 = 4,
    Double = 5
}

internal enum MpvEventId
{
    None = 0,
    Shutdown = 1,
    StartFile = 6,
    EndFile = 7,
    FileLoaded = 8,
    PropertyChange = 22
}

internal enum MpvEndFileReason
{
    Eof = 0,
    Stop = 2,
    Quit = 3,
    Error = 4,
    Redirect = 5
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvEvent
{
    public MpvEventId EventId;
    public int Error;
    public ulong ReplyUserdata;
    public IntPtr Data;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvEventProperty
{
    public IntPtr Name;
    public MpvFormat Format;
    public IntPtr Data;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvEventEndFile
{
    public MpvEndFileReason Reason;
    public int Error;
    public long PlaylistEntryId;
    public long PlaylistInsertId;
    public int PlaylistInsertNumEntries;
}

/// <summary>
/// Direct UTF-8-safe P/Invoke layer for libmpv-2.dll (64-bit Windows).
/// Ensures Persian/Unicode filenames, folder paths, and subtitle names work reliably.
/// </summary>
internal static class MpvNative
{
    private const string DllName = "libmpv-2.dll";

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern ulong mpv_client_api_version();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr mpv_create();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_initialize(IntPtr ctx);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_terminate_destroy(IntPtr ctx);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_wakeup(IntPtr ctx);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_free(IntPtr data);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr mpv_error_string(int error);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr mpv_wait_event(IntPtr ctx, double timeout);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_set_option(IntPtr ctx, byte[] name, MpvFormat format, ref long data);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_set_option_string(IntPtr ctx, byte[] name, byte[] data);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_set_property_string(IntPtr ctx, byte[] name, byte[] data);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr mpv_get_property_string(IntPtr ctx, byte[] name);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_get_property(IntPtr ctx, byte[] name, MpvFormat format, out double data);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_get_property(IntPtr ctx, byte[] name, MpvFormat format, out int data);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_set_property(IntPtr ctx, byte[] name, MpvFormat format, ref double data);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_set_property(IntPtr ctx, byte[] name, MpvFormat format, ref int data);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_observe_property(IntPtr ctx, ulong replyUserdata, byte[] name, MpvFormat format);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_command(IntPtr ctx, IntPtr[] args);

    public static byte[] ToUtf8Z(string value)
    {
        int len = Encoding.UTF8.GetByteCount(value);
        byte[] buf = new byte[len + 1];
        Encoding.UTF8.GetBytes(value, 0, value.Length, buf, 0);
        buf[len] = 0;
        return buf;
    }

    public static string PtrToUtf8(IntPtr ptr) =>
        ptr == IntPtr.Zero ? string.Empty : (Marshal.PtrToStringUTF8(ptr) ?? string.Empty);

    public static string GetErrorText(int code) => PtrToUtf8(mpv_error_string(code));

    public static int SetOptionInt64(IntPtr ctx, string name, long value) =>
        mpv_set_option(ctx, ToUtf8Z(name), MpvFormat.Int64, ref value);

    public static int SetOptionString(IntPtr ctx, string name, string value) =>
        mpv_set_option_string(ctx, ToUtf8Z(name), ToUtf8Z(value));

    public static int SetPropertyString(IntPtr ctx, string name, string value) =>
        mpv_set_property_string(ctx, ToUtf8Z(name), ToUtf8Z(value));

    public static string? GetPropertyString(IntPtr ctx, string name)
    {
        IntPtr ptr = mpv_get_property_string(ctx, ToUtf8Z(name));
        if (ptr == IntPtr.Zero) return null;
        try { return PtrToUtf8(ptr); }
        finally { mpv_free(ptr); }
    }

    public static bool TryGetDouble(IntPtr ctx, string name, out double value) =>
        mpv_get_property(ctx, ToUtf8Z(name), MpvFormat.Double, out value) >= 0;

    public static bool TryGetFlag(IntPtr ctx, string name, out bool value)
    {
        int raw;
        bool ok = mpv_get_property(ctx, ToUtf8Z(name), MpvFormat.Flag, out raw) >= 0;
        value = raw != 0;
        return ok;
    }

    public static int SetDouble(IntPtr ctx, string name, double value) =>
        mpv_set_property(ctx, ToUtf8Z(name), MpvFormat.Double, ref value);

    public static int SetFlag(IntPtr ctx, string name, bool value)
    {
        int raw = value ? 1 : 0;
        return mpv_set_property(ctx, ToUtf8Z(name), MpvFormat.Flag, ref raw);
    }

    public static int ObserveProperty(IntPtr ctx, ulong userdata, string name, MpvFormat format) =>
        mpv_observe_property(ctx, userdata, ToUtf8Z(name), format);

    public static int Command(IntPtr ctx, params string[] args)
    {
        var ptrs = new IntPtr[args.Length + 1];
        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                byte[] utf8 = ToUtf8Z(args[i]);
                IntPtr mem = Marshal.AllocHGlobal(utf8.Length);
                Marshal.Copy(utf8, 0, mem, utf8.Length);
                ptrs[i] = mem;
            }
            ptrs[args.Length] = IntPtr.Zero;
            return mpv_command(ctx, ptrs);
        }
        finally
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (ptrs[i] != IntPtr.Zero) Marshal.FreeHGlobal(ptrs[i]);
            }
        }
    }
}

using System.Runtime.InteropServices;

namespace BRPLAYER.Services;

public sealed record DeleteResult(bool Success, string Message);

/// <summary>
/// Safely moves files or folders to the Windows Recycle Bin (never permanent wipe)
/// and retries briefly after releasing active media handles from libmpv.
/// </summary>
public sealed class SafeDeleteService
{
    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCTW
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref SHFILEOPSTRUCTW fileOp);

    public async Task<DeleteResult> MoveToRecycleBinAsync(
        string targetPath,
        Func<Task>? releaseLockCallback = null,
        int maxRetries = 6)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
            return new DeleteResult(false, "Target path is empty.");

        string fullPath = Path.GetFullPath(targetPath);
        if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
            return new DeleteResult(true, "Target already absent from disk.");

        if (releaseLockCallback is not null)
        {
            await releaseLockCallback();
            await Task.Delay(120);
        }

        int lastCode = -1;
        for (int attempt = 0; attempt < maxRetries; attempt++)
        {
            var op = new SHFILEOPSTRUCTW
            {
                hwnd = IntPtr.Zero,
                wFunc = FO_DELETE,
                pFrom = fullPath + "\0\0",
                pTo = null,
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI,
                fAnyOperationsAborted = false,
                hNameMappings = IntPtr.Zero,
                lpszProgressTitle = null
            };

            lastCode = SHFileOperationW(ref op);
            if (lastCode == 0 && !op.fAnyOperationsAborted)
                return new DeleteResult(true, "Moved safely to Recycle Bin.");

            if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
                return new DeleteResult(true, "Removed from disk.");

            await Task.Delay(150 * (attempt + 1));
        }

        return new DeleteResult(false, $"Could not move to Recycle Bin (Win32 code {lastCode}). File may be locked by another program.");
    }
}

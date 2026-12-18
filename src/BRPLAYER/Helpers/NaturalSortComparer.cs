using System.Runtime.InteropServices;

namespace BRPLAYER.Helpers;

/// <summary>
/// Sorts filenames naturally (e.g., "Lesson 2.mp4" before "Lesson 10.mp4")
/// and handles Persian/Unicode characters consistently using Windows StrCmpLogicalW.
/// </summary>
public sealed class NaturalSortComparer : IComparer<string>
{
    public static NaturalSortComparer Instance { get; } = new();

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string psz1, string psz2);

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;
        return StrCmpLogicalW(x, y);
    }
}

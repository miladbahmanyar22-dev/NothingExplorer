using System.Runtime.InteropServices;

namespace NothingExplorer.Core.Helpers;

public static class FormattingHelper
{
    private static readonly string[] SizeSuffixes = ["B", "KB", "MB", "GB", "TB", "PB"];

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0)
        {
            return "—";
        }

        if (bytes == 0)
        {
            return "0 B";
        }

        double value = bytes;
        int suffixIndex = 0;

        while (value >= 1024 && suffixIndex < SizeSuffixes.Length - 1)
        {
            value /= 1024;
            suffixIndex++;
        }

        return suffixIndex == 0
            ? $"{value:0} {SizeSuffixes[suffixIndex]}"
            : value >= 100
                ? $"{value:0.#} {SizeSuffixes[suffixIndex]}"
                : $"{value:0.##} {SizeSuffixes[suffixIndex]}";
    }

    public static string FormatTimestamp(DateTime dt)
    {
        if (dt == DateTime.MinValue)
        {
            return "—";
        }

        return dt.ToString("yyyy-MM-dd  HH:mm");
    }
}

/// <summary>
/// Natural Windows Explorer string ordering (e.g., item2 before item10) via Shlwapi.StrCmpLogicalW.
/// </summary>
public sealed class NaturalStringComparer : IComparer<string>
{
    public static readonly NaturalStringComparer Instance = new();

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

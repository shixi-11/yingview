using System.Runtime.InteropServices;

namespace YingView.Core;

/// <summary>Compares names the way File Explorer sorts by name. Names Explorer treats as equal keep a fixed ordinal order.</summary>
public sealed class NaturalStringComparer : IComparer<string?>
{
    public static NaturalStringComparer Explorer { get; } = new();

    public int Compare(string? x, string? y)
    {
        if (x is null || y is null) return string.CompareOrdinal(x, y);
        var result = StrCmpLogicalW(x, y);
        return result != 0 ? result : string.CompareOrdinal(x, y);
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StrCmpLogicalW(string x, string y);
}

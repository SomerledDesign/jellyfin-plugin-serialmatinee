using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.SerialMatinee;

/// <summary>Sorts "Chapter 2" before "Chapter 10".</summary>
public sealed class NaturalComparer : IComparer<string?>
{
    public static readonly NaturalComparer Instance = new();

    public int Compare(string? strA, string? strB)
    {
        if (ReferenceEquals(strA, strB)) return 0;
        if (strA is null) return -1;
        if (strB is null) return 1;
        int i32A = 0, i32B = 0;
        while (i32A < strA.Length && i32B < strB.Length)
        {
            if (char.IsDigit(strA[i32A]) && char.IsDigit(strB[i32B]))
            {
                int i32StartA = i32A, i32StartB = i32B;
                while (i32A < strA.Length && char.IsDigit(strA[i32A])) i32A++;
                while (i32B < strB.Length && char.IsDigit(strB[i32B])) i32B++;
                string strNumA = strA.Substring(i32StartA, i32A - i32StartA).TrimStart('0');
                string strNumB = strB.Substring(i32StartB, i32B - i32StartB).TrimStart('0');
                if (strNumA.Length != strNumB.Length) return strNumA.Length.CompareTo(strNumB.Length);
                int i32Cmp = string.CompareOrdinal(strNumA, strNumB);
                if (i32Cmp != 0) return i32Cmp;
            }
            else
            {
                int i32Cmp = char.ToUpperInvariant(strA[i32A]).CompareTo(char.ToUpperInvariant(strB[i32B]));
                if (i32Cmp != 0) return i32Cmp;
                i32A++;
                i32B++;
            }
        }
        return (strA.Length - i32A).CompareTo(strB.Length - i32B);
    }
}

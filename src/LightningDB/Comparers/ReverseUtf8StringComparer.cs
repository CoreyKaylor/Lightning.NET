using System;
using System.Collections.Generic;

namespace LightningDB.Comparers;

/// <summary>
/// Compares MDBValue instances as UTF-8 encoded strings in descending order.
/// </summary>
public sealed class ReverseUtf8StringComparer : IComparer<MDBValue>
#if NET7_0_OR_GREATER
    , INativeComparer
#endif
{
    public static readonly ReverseUtf8StringComparer Instance = new();

    private ReverseUtf8StringComparer() { }

    public int Compare(MDBValue x, MDBValue y)
        => y.AsSpan().SequenceCompareTo(x.AsSpan());

#if NET7_0_OR_GREATER
    unsafe delegate* unmanaged[Cdecl]<MDBValue*, MDBValue*, int> INativeComparer.NativeComparePointer => &ReverseBitwiseComparer.CompareNative;
#endif
}

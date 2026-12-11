using System;
using System.Collections.Generic;

namespace LightningDB.Comparers;

/// <summary>
/// Compares MDBValue instances as UTF-8 encoded strings using ordinal comparison.
/// </summary>
public sealed class Utf8StringComparer : IComparer<MDBValue>
#if NET7_0_OR_GREATER
    , INativeComparer
#endif
{
    public static readonly Utf8StringComparer Instance = new();

    private Utf8StringComparer() { }

    public int Compare(MDBValue x, MDBValue y)
        => x.AsSpan().SequenceCompareTo(y.AsSpan());

#if NET7_0_OR_GREATER
    unsafe delegate* unmanaged[Cdecl]<MDBValue*, MDBValue*, int> INativeComparer.NativeComparePointer => &BitwiseComparer.CompareNative;
#endif
}

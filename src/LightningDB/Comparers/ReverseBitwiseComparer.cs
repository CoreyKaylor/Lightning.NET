using System;
using System.Collections.Generic;
#if NET7_0_OR_GREATER
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
#endif

namespace LightningDB.Comparers;

/// <summary>
/// Compares MDBValue instances using lexicographic byte comparison in descending order.
/// </summary>
public sealed class ReverseBitwiseComparer : IComparer<MDBValue>
#if NET7_0_OR_GREATER
    , INativeComparer
#endif
{
    public static readonly ReverseBitwiseComparer Instance = new();

    private ReverseBitwiseComparer() { }

    public int Compare(MDBValue x, MDBValue y)
        => y.AsSpan().SequenceCompareTo(x.AsSpan());

#if NET7_0_OR_GREATER
    unsafe delegate* unmanaged[Cdecl]<MDBValue*, MDBValue*, int> INativeComparer.NativeComparePointer => &CompareNative;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    internal static unsafe int CompareNative(MDBValue* x, MDBValue* y)
        => y->AsSpan().SequenceCompareTo(x->AsSpan());
#endif
}

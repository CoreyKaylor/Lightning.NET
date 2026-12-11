using System;
using System.Collections.Generic;
#if NET7_0_OR_GREATER
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
#endif

namespace LightningDB.Comparers;

/// <summary>
/// Compares MDBValue instances using lexicographic byte comparison (memcmp-style).
/// </summary>
public sealed class BitwiseComparer : IComparer<MDBValue>
#if NET7_0_OR_GREATER
    , INativeComparer
#endif
{
    public static readonly BitwiseComparer Instance = new();

    private BitwiseComparer() { }

    public int Compare(MDBValue x, MDBValue y)
        => x.AsSpan().SequenceCompareTo(y.AsSpan());

#if NET7_0_OR_GREATER
    unsafe delegate* unmanaged[Cdecl]<MDBValue*, MDBValue*, int> INativeComparer.NativeComparePointer => &CompareNative;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    internal static unsafe int CompareNative(MDBValue* x, MDBValue* y)
        => x->AsSpan().SequenceCompareTo(y->AsSpan());
#endif
}

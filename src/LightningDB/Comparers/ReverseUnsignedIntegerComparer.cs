using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
#if NET7_0_OR_GREATER
using System.Runtime.InteropServices;
#endif

namespace LightningDB.Comparers;

/// <summary>
/// Compares MDBValue instances as unsigned integers (uint or ulong) in descending order.
/// Supports 4-byte and 8-byte values. Falls back to reverse bitwise comparison for other sizes.
/// </summary>
public sealed class ReverseUnsignedIntegerComparer : IComparer<MDBValue>
#if NET7_0_OR_GREATER
    , INativeComparer
#endif
{
    public static readonly ReverseUnsignedIntegerComparer Instance = new();

    private ReverseUnsignedIntegerComparer() { }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Compare(MDBValue x, MDBValue y) => CompareCore(x, y);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe int CompareCore(MDBValue x, MDBValue y)
    {
        if (x.size == 4 && y.size == 4)
            return Unsafe.ReadUnaligned<uint>(y.data).CompareTo(Unsafe.ReadUnaligned<uint>(x.data));

        if (x.size == 8 && y.size == 8)
            return Unsafe.ReadUnaligned<ulong>(y.data).CompareTo(Unsafe.ReadUnaligned<ulong>(x.data));

        return y.AsSpan().SequenceCompareTo(x.AsSpan());
    }

#if NET7_0_OR_GREATER
    unsafe delegate* unmanaged[Cdecl]<MDBValue*, MDBValue*, int> INativeComparer.NativeComparePointer => &CompareNative;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int CompareNative(MDBValue* x, MDBValue* y) => CompareCore(*x, *y);
#endif
}

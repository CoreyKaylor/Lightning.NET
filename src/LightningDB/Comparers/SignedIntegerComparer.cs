using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
#if NET7_0_OR_GREATER
using System.Runtime.InteropServices;
#endif

namespace LightningDB.Comparers;

/// <summary>
/// Compares MDBValue instances as signed integers (int or long).
/// Supports 4-byte and 8-byte values. Negative values sort before positive values.
/// Falls back to bitwise comparison for other sizes.
/// </summary>
public sealed class SignedIntegerComparer : IComparer<MDBValue>
#if NET7_0_OR_GREATER
    , INativeComparer
#endif
{
    public static readonly SignedIntegerComparer Instance = new();

    private SignedIntegerComparer() { }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Compare(MDBValue x, MDBValue y) => CompareCore(x, y);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe int CompareCore(MDBValue x, MDBValue y)
    {
        if (x.size == 4 && y.size == 4)
            return Unsafe.ReadUnaligned<int>(x.data).CompareTo(Unsafe.ReadUnaligned<int>(y.data));

        if (x.size == 8 && y.size == 8)
            return Unsafe.ReadUnaligned<long>(x.data).CompareTo(Unsafe.ReadUnaligned<long>(y.data));

        return x.AsSpan().SequenceCompareTo(y.AsSpan());
    }

#if NET7_0_OR_GREATER
    unsafe delegate* unmanaged[Cdecl]<MDBValue*, MDBValue*, int> INativeComparer.NativeComparePointer => &CompareNative;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int CompareNative(MDBValue* x, MDBValue* y) => CompareCore(*x, *y);
#endif
}

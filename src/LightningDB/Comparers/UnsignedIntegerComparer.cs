using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
#if NET7_0_OR_GREATER
using System.Runtime.InteropServices;
#endif

namespace LightningDB.Comparers;

/// <summary>
/// Compares MDBValue instances as unsigned integers (uint or ulong).
/// Supports 4-byte and 8-byte values. Matches LMDB's MDB_INTEGERKEY behavior.
/// Falls back to bitwise comparison for other sizes.
/// </summary>
public sealed class UnsignedIntegerComparer : IComparer<MDBValue>
#if NET7_0_OR_GREATER
    , INativeComparer
#endif
{
    public static readonly UnsignedIntegerComparer Instance = new();

    private UnsignedIntegerComparer() { }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Compare(MDBValue x, MDBValue y) => CompareCore(x, y);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe int CompareCore(MDBValue x, MDBValue y)
    {
        if (x.size == 4 && y.size == 4)
            return Unsafe.ReadUnaligned<uint>(x.data).CompareTo(Unsafe.ReadUnaligned<uint>(y.data));

        if (x.size == 8 && y.size == 8)
            return Unsafe.ReadUnaligned<ulong>(x.data).CompareTo(Unsafe.ReadUnaligned<ulong>(y.data));

        return x.AsSpan().SequenceCompareTo(y.AsSpan());
    }

#if NET7_0_OR_GREATER
    unsafe delegate* unmanaged[Cdecl]<MDBValue*, MDBValue*, int> INativeComparer.NativeComparePointer => &CompareNative;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int CompareNative(MDBValue* x, MDBValue* y) => CompareCore(*x, *y);
#endif
}

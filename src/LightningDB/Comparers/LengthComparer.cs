using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
#if NET7_0_OR_GREATER
using System.Runtime.InteropServices;
#endif

namespace LightningDB.Comparers;

/// <summary>
/// Compares MDBValue instances by length first, then by content.
/// Shorter values sort before longer values.
/// </summary>
public sealed class LengthComparer : IComparer<MDBValue>
#if NET7_0_OR_GREATER
    , INativeComparer
#endif
{
    public static readonly LengthComparer Instance = new();

    private LengthComparer() { }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Compare(MDBValue x, MDBValue y) => CompareCore(x, y);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CompareCore(MDBValue x, MDBValue y)
    {
        var lengthCmp = x.Length.CompareTo(y.Length);
        return lengthCmp != 0 ? lengthCmp : x.AsSpan().SequenceCompareTo(y.AsSpan());
    }

#if NET7_0_OR_GREATER
    unsafe delegate* unmanaged[Cdecl]<MDBValue*, MDBValue*, int> INativeComparer.NativeComparePointer => &CompareNative;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int CompareNative(MDBValue* x, MDBValue* y) => CompareCore(*x, *y);
#endif
}

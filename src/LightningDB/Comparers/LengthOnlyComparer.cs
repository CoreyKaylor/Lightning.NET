using System.Collections.Generic;
#if NET7_0_OR_GREATER
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
#endif

namespace LightningDB.Comparers;

/// <summary>
/// Compares MDBValue instances by length only, ignoring content.
/// Values of equal length are considered equal regardless of content.
/// </summary>
public sealed class LengthOnlyComparer : IComparer<MDBValue>
#if NET7_0_OR_GREATER
    , INativeComparer
#endif
{
    public static readonly LengthOnlyComparer Instance = new();

    private LengthOnlyComparer() { }

    public int Compare(MDBValue x, MDBValue y)
        => x.Length.CompareTo(y.Length);

#if NET7_0_OR_GREATER
    unsafe delegate* unmanaged[Cdecl]<MDBValue*, MDBValue*, int> INativeComparer.NativeComparePointer => &CompareNative;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int CompareNative(MDBValue* x, MDBValue* y)
        => x->Length.CompareTo(y->Length);
#endif
}

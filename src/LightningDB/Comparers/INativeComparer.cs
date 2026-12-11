#if NET7_0_OR_GREATER
namespace LightningDB.Comparers;

/// <summary>
/// Implemented by built-in comparers to expose a direct unmanaged function pointer
/// (<c>[UnmanagedCallersOnly]</c>), bypassing delegate marshalling, <c>GCHandle</c> pinning,
/// and virtual <see cref="System.Collections.Generic.IComparer{T}"/> dispatch on every B-tree comparison.
/// </summary>
internal unsafe interface INativeComparer
{
    delegate* unmanaged[Cdecl]<MDBValue*, MDBValue*, int> NativeComparePointer { get; }
}
#endif

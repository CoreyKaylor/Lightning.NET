using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using LightningDB.Comparers;
using LightningDB.Native;
using static LightningDB.Native.Lmdb;

namespace LightningDB;

/// <summary>
/// Represents the configuration for a database in the LightningDB library.
/// Allows setting custom flags and configuring comparer logic for database operations.
/// </summary>
public class DatabaseConfiguration
{
    internal static readonly DatabaseConfiguration Default = new();

    private IComparer<MDBValue>? _comparer;
    private IComparer<MDBValue>? _duplicatesComparer;

    public DatabaseConfiguration()
    {
        Flags = DatabaseOpenFlags.None;
    }

    /// <summary>
    /// Gets or sets the configuration flags used when opening a database.
    /// </summary>
    /// <remarks>
    /// The <see cref="Flags"/> property specifies the behavior of the database based on the combination of
    /// values from the <see cref="DatabaseOpenFlags"/> enumeration. These flags determine how the database
    /// should be opened and interacted with, such as creating new databases, sorting duplicates, or using
    /// integer keys. The default value is <see cref="DatabaseOpenFlags.None"/>.
    /// </remarks>
    public DatabaseOpenFlags Flags { get; set; }


    internal unsafe IDisposable? ConfigureDatabase(LightningTransaction tx, LightningDatabase db)
    {
        if (_comparer is null && _duplicatesComparer is null)
            return null;

        ComparerKeepAlive? pinnedComparer = null;
        try
        {
            if (_comparer != null)
            {
#if NET7_0_OR_GREATER
                if (_comparer is INativeComparer nativeComparer)
                {
                    mdb_set_compare(tx._handle, db._handle, nativeComparer.NativeComparePointer).ThrowOnError();
                }
                else
#endif
                {
                    pinnedComparer ??= new ComparerKeepAlive();
                    CompareFunction compare = Compare;
                    pinnedComparer.AddComparer(compare);
                    mdb_set_compare(tx._handle, db._handle, compare).ThrowOnError();
                }
            }

            if (_duplicatesComparer != null)
            {
#if NET7_0_OR_GREATER
                if (_duplicatesComparer is INativeComparer nativeDupComparer)
                {
                    mdb_set_dupsort(tx._handle, db._handle, nativeDupComparer.NativeComparePointer).ThrowOnError();
                }
                else
#endif
                {
                    pinnedComparer ??= new ComparerKeepAlive();
                    CompareFunction dupCompare = IsDuplicate;
                    pinnedComparer.AddComparer(dupCompare);
                    mdb_set_dupsort(tx._handle, db._handle, dupCompare).ThrowOnError();
                }
            }
        }
        catch
        {
            pinnedComparer?.Dispose();
            throw;
        }

        return pinnedComparer;
    }

    private int Compare(ref MDBValue left, ref MDBValue right)
    {
        return _comparer!.Compare(left, right);
    }

    private int IsDuplicate(ref MDBValue left, ref MDBValue right)
    {
        return _duplicatesComparer!.Compare(left, right);
    }

    /// <summary>
    /// Sets a custom comparer for database operations using the specified comparer.
    /// </summary>
    /// <param name="comparer">
    /// The comparer implementation to use for comparing MDBValue objects.
    /// </param>
    public void CompareWith(IComparer<MDBValue> comparer)
    {
        _comparer = comparer;
    }

    /// <summary>
    /// Sets a custom comparer for detecting duplicate records in the database.
    /// </summary>
    /// <param name="comparer">
    /// The comparer implementation to use for identifying duplicates between MDBValue objects.
    /// </param>
    public void FindDuplicatesWith(IComparer<MDBValue> comparer)
    {
        _duplicatesComparer = comparer;
    }

    private class ComparerKeepAlive : IDisposable
    {
        private readonly List<GCHandle> _comparisons = [with(capacity: 2)];

        public void AddComparer(CompareFunction compare)
        {
            var handle = GCHandle.Alloc(compare);
            _comparisons.Add(handle);
        }

        public void Dispose()
        {
            for (var i = 0; i < _comparisons.Count; ++i)
            {
                _comparisons[i].Free();
            }
        }
    }
}
using System;
using System.Runtime.CompilerServices;

using static LightningDB.Native.Lmdb;

namespace LightningDB;

/// <summary>
/// A zero-allocation, stack-scoped LMDB cursor.
/// </summary>
/// <remarks>
/// Being a <see langword="ref struct"/>, <see cref="LightningValueCursor"/> incurs no managed heap allocation
/// or finalizer registration, and enforces LMDB's single-thread, non-async-crossing cursor rules at compile time.
/// Navigation and seek operations populate <see cref="CurrentKey"/> and <see cref="CurrentValue"/> directly in place
/// without intermediate tuple copies.
///
/// Always dispose with a <see langword="using"/> declaration before the transaction ends (for read-only transactions)
/// and before closing the environment. For long-lived pooled read-only cursors stored on the heap, use
/// <see cref="LightningCursor"/> instead.
/// </remarks>
#if NET5_0_OR_GREATER
[SkipLocalsInit]
#endif
public ref struct LightningValueCursor
#if NET9_0_OR_GREATER
    : IDisposable
#endif
{
    private nint _handle;
    private LightningTransaction? _transaction;
    private readonly LightningDatabase? _database;
    private MDBValue _key;
    private MDBValue _value;

    internal LightningValueCursor(LightningDatabase db, LightningTransaction txn)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(txn);

        mdb_cursor_open(txn._handle, db._handle, out _handle).ThrowOnError();
        _database = db;
        _transaction = txn;
        _key = default;
        _value = default;
    }

    /// <summary>
    /// Cursor's current transaction.
    /// </summary>
    public readonly LightningTransaction Transaction =>
        _transaction ?? throw new ObjectDisposedException(nameof(LightningValueCursor));

    /// <summary>
    /// The database that the cursor is associated with.
    /// </summary>
    public readonly LightningDatabase Database =>
        _database ?? throw new ObjectDisposedException(nameof(LightningValueCursor));

    /// <summary>
    /// Zero-copy span over the key at the cursor's current position, or empty if unpositioned or not populated by the last operation.
    /// Valid until the next cursor move, write operation, or end of transaction.
    /// </summary>
    public readonly ReadOnlySpan<byte> CurrentKey => _key.AsSpan();

    /// <summary>
    /// Zero-copy span over the value at the cursor's current position, or empty if unpositioned.
    /// Valid until the next cursor move, write operation, or end of transaction.
    /// </summary>
    public readonly ReadOnlySpan<byte> CurrentValue => _value.AsSpan();

    /// <summary>
    /// The raw <see cref="MDBValue"/> for the current key (useful for typed <see cref="MDBValue.Read{T}"/> / <see cref="MDBValue.Cast{T}"/>).
    /// </summary>
    public readonly MDBValue Key => _key;

    /// <summary>
    /// The raw <see cref="MDBValue"/> for the current value (useful for typed <see cref="MDBValue.Read{T}"/> / <see cref="MDBValue.Cast{T}"/>).
    /// </summary>
    public readonly MDBValue Value => _value;

    /// <summary>
    /// Returns true if the cursor is currently positioned on a named sub-database record in the main database.
    /// </summary>
    public readonly bool IsDatabase => _handle != 0 && mdb_cursor_is_db(_handle) != 0;

    /// <summary>
    /// Execute a raw <see cref="CursorOperation"/> that takes no input key/value, updating <see cref="CurrentKey"/> and <see cref="CurrentValue"/> in place.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MDBResultCode Get(CursorOperation operation)
    {
        var result = mdb_cursor_get(_handle, ref _key, ref _value, operation);
        if (result != MDBResultCode.Success)
        {
            _key = default;
            _value = default;
        }
        return result;
    }

    /// <summary>
    /// Position at first key/data item.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MDBResultCode First() => Get(CursorOperation.First);

    /// <summary>
    /// Position at first data item of current key. Only for MDB_DUPSORT.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MDBResultCode FirstDuplicate() => Get(CursorOperation.FirstDuplicate);

    /// <summary>
    /// Position at last key/data item.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MDBResultCode Last() => Get(CursorOperation.Last);

    /// <summary>
    /// Position at last data item of current key. Only for MDB_DUPSORT.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MDBResultCode LastDuplicate() => Get(CursorOperation.LastDuplicate);

    /// <summary>
    /// Populate <see cref="CurrentKey"/> and <see cref="CurrentValue"/> at the current cursor position.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MDBResultCode GetCurrent() => Get(CursorOperation.GetCurrent);

    /// <summary>
    /// Position at next data item.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MDBResultCode Next() => Get(CursorOperation.Next);

    /// <summary>
    /// Position at next data item of current key. Only for MDB_DUPSORT.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MDBResultCode NextDuplicate() => Get(CursorOperation.NextDuplicate);

    /// <summary>
    /// Position at first data item of next key. Only for MDB_DUPSORT.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MDBResultCode NextNoDuplicate() => Get(CursorOperation.NextNoDuplicate);

    /// <summary>
    /// Position at previous data item.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MDBResultCode Previous() => Get(CursorOperation.Previous);

    /// <summary>
    /// Position at previous data item of current key. Only for MDB_DUPSORT.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MDBResultCode PreviousDuplicate() => Get(CursorOperation.PreviousDuplicate);

    /// <summary>
    /// Position at last data item of previous key. Only for MDB_DUPSORT.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MDBResultCode PreviousNoDuplicate() => Get(CursorOperation.PreviousNoDuplicate);

    /// <summary>
    /// Position at specified key and populate <see cref="CurrentValue"/> (note: LMDB's MDB_SET does not populate key;
    /// <see cref="CurrentKey"/> is cleared—use <see cref="SetKey"/> if you also need <see cref="CurrentKey"/>).
    /// </summary>
    public unsafe MDBResultCode Set(scoped ReadOnlySpan<byte> key)
    {
        fixed (byte* keyPtr = key)
        {
            var mdbKey = new MDBValue(key.Length, keyPtr);
            _value = default;
            var result = mdb_cursor_get(_handle, ref mdbKey, ref _value, CursorOperation.Set);
            _key = default;
            if (result != MDBResultCode.Success)
                _value = default;
            return result;
        }
    }

    /// <summary>
    /// Position at specified key and populate both <see cref="CurrentKey"/> and <see cref="CurrentValue"/>.
    /// </summary>
    public unsafe MDBResultCode SetKey(scoped ReadOnlySpan<byte> key)
    {
        fixed (byte* keyPtr = key)
        {
            var mdbKey = new MDBValue(key.Length, keyPtr);
            var mdbValue = default(MDBValue);
            var result = mdb_cursor_get(_handle, ref mdbKey, ref mdbValue, CursorOperation.SetKey);
            if (result == MDBResultCode.Success)
            {
                _key = mdbKey;
                _value = mdbValue;
            }
            else
            {
                _key = default;
                _value = default;
            }
            return result;
        }
    }

    /// <summary>
    /// Position at first key greater than or equal to <paramref name="key"/> and populate both
    /// <see cref="CurrentKey"/> and <see cref="CurrentValue"/> in a single native call.
    /// </summary>
    public unsafe MDBResultCode SetRange(scoped ReadOnlySpan<byte> key)
    {
        fixed (byte* keyPtr = key)
        {
            var mdbKey = new MDBValue(key.Length, keyPtr);
            var mdbValue = default(MDBValue);
            var result = mdb_cursor_get(_handle, ref mdbKey, ref mdbValue, CursorOperation.SetRange);
            if (result == MDBResultCode.Success)
            {
                _key = mdbKey;
                _value = mdbValue;
            }
            else
            {
                _key = default;
                _value = default;
            }
            return result;
        }
    }

    /// <summary>
    /// Position at exact key/data pair and populate <see cref="CurrentValue"/>. Only for MDB_DUPSORT.
    /// </summary>
    public unsafe MDBResultCode GetBoth(scoped ReadOnlySpan<byte> key, scoped ReadOnlySpan<byte> value)
    {
        fixed (byte* keyPtr = key)
        fixed (byte* valPtr = value)
        {
            var mdbKey = new MDBValue(key.Length, keyPtr);
            var mdbValue = new MDBValue(value.Length, valPtr);
            var result = mdb_cursor_get(_handle, ref mdbKey, ref mdbValue, CursorOperation.GetBoth);
            _key = default;
            _value = result == MDBResultCode.Success ? mdbValue : default;
            return result;
        }
    }

    /// <summary>
    /// Position at key and nearest duplicate data item greater than or equal to <paramref name="value"/>,
    /// populating <see cref="CurrentValue"/> in a single native call. Only for MDB_DUPSORT.
    /// </summary>
    public unsafe MDBResultCode GetBothRange(scoped ReadOnlySpan<byte> key, scoped ReadOnlySpan<byte> value)
    {
        fixed (byte* keyPtr = key)
        fixed (byte* valPtr = value)
        {
            var mdbKey = new MDBValue(key.Length, keyPtr);
            var mdbValue = new MDBValue(value.Length, valPtr);
            var result = mdb_cursor_get(_handle, ref mdbKey, ref mdbValue, CursorOperation.GetBothRange);
            _key = default;
            _value = result == MDBResultCode.Success ? mdbValue : default;
            return result;
        }
    }

    /// <summary>
    /// Move to first key/data item. Returns true if found, false if the database is empty; throws on read errors.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryMoveFirst() => CheckReadSuccess(First());

    /// <summary>
    /// Move to last key/data item. Returns true if found, false if the database is empty; throws on read errors.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryMoveLast() => CheckReadSuccess(Last());

    /// <summary>
    /// Move to next key/data item (or first if uninitialized). Returns true if found, false at EOF; throws on read errors.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryMoveNext() => CheckReadSuccess(Next());

    /// <summary>
    /// Move to previous key/data item (or last if uninitialized). Returns true if found, false at beginning; throws on read errors.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryMovePrevious() => CheckReadSuccess(Previous());

    /// <summary>
    /// Move to next duplicate data item for the current key. Only for MDB_DUPSORT.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryMoveNextDuplicate() => CheckReadSuccess(NextDuplicate());

    /// <summary>
    /// Move to previous duplicate data item for the current key. Only for MDB_DUPSORT.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryMovePreviousDuplicate() => CheckReadSuccess(PreviousDuplicate());

    /// <summary>
    /// Move to first data item of the next key. Only for MDB_DUPSORT.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryMoveNextNoDuplicate() => CheckReadSuccess(NextNoDuplicate());

    /// <summary>
    /// Move to last data item of the previous key. Only for MDB_DUPSORT.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryMovePreviousNoDuplicate() => CheckReadSuccess(PreviousNoDuplicate());

    /// <summary>
    /// Position at exact <paramref name="key"/> and populate <see cref="CurrentKey"/> and <see cref="CurrentValue"/>.
    /// Returns true if found, false if not found; throws on read errors.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TrySetKey(scoped ReadOnlySpan<byte> key) => CheckReadSuccess(SetKey(key));

    /// <summary>
    /// Position at first key greater than or equal to <paramref name="key"/> and populate <see cref="CurrentKey"/>
    /// and <see cref="CurrentValue"/>. Returns true if found, false if none; throws on read errors.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TrySetRange(scoped ReadOnlySpan<byte> key) => CheckReadSuccess(SetRange(key));

    /// <summary>
    /// Position at exact key/value pair and populate <see cref="CurrentValue"/>. Only for MDB_DUPSORT.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetBoth(scoped ReadOnlySpan<byte> key, scoped ReadOnlySpan<byte> value) => CheckReadSuccess(GetBoth(key, value));

    /// <summary>
    /// Position at key and nearest duplicate value greater than or equal to <paramref name="value"/>,
    /// populating <see cref="CurrentValue"/>. Only for MDB_DUPSORT.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetBothRange(scoped ReadOnlySpan<byte> key, scoped ReadOnlySpan<byte> value) => CheckReadSuccess(GetBothRange(key, value));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool CheckReadSuccess(MDBResultCode result)
    {
        if (result == MDBResultCode.Success)
            return true;
        result.ThrowOnReadError();
        return false;
    }

    /// <summary>
    /// Store a key/value pair by cursor.
    /// </summary>
    public unsafe MDBResultCode Put(scoped ReadOnlySpan<byte> key, scoped ReadOnlySpan<byte> value, CursorPutOptions options = CursorPutOptions.None)
    {
        fixed (byte* keyPtr = key)
        fixed (byte* valPtr = value)
        {
            var mdbKey = new MDBValue(key.Length, keyPtr);
            var mdbValue = new MDBValue(value.Length, valPtr);
            return mdb_cursor_put(_handle, ref mdbKey, ref mdbValue, options);
        }
    }

    /// <summary>
    /// Reserve space for a value of the specified size by cursor without copying input data,
    /// returning a writable <see cref="Span{T}"/> pointing directly to database memory.
    /// </summary>
    /// <remarks>
    /// The caller must populate all reserved bytes before the next write operation or the end of the transaction.
    /// Must not be used on databases opened with <see cref="DatabaseOpenFlags.DuplicatesSort"/>.
    /// </remarks>
    public unsafe MDBResultCode Reserve(
        scoped ReadOnlySpan<byte> key,
        int valueSize,
        out Span<byte> reserved,
        CursorPutOptions options = CursorPutOptions.None)
    {
        if (valueSize < 0)
            throw new ArgumentOutOfRangeException(nameof(valueSize), valueSize, "Value size cannot be negative.");

        fixed (byte* keyPtr = key)
        {
            var mdbKey = new MDBValue(key.Length, keyPtr);
            var mdbValue = new MDBValue(valueSize, null);
            var result = mdb_cursor_put(_handle, ref mdbKey, ref mdbValue, options | CursorPutOptions.ReserveSpace);
            reserved = result == MDBResultCode.Success ? mdbValue.AsWritableSpan() : default;
            return result;
        }
    }

    /// <summary>
    /// Store multiple contiguous fixed-size data elements for a key in a single call. Only for MDB_DUPFIXED.
    /// </summary>
    public unsafe MDBResultCode PutMultiple<T>(
        scoped ReadOnlySpan<byte> key,
        scoped ReadOnlySpan<T> values,
        out int itemsStored,
        CursorPutOptions options = CursorPutOptions.None)
        where T : unmanaged
    {
        fixed (byte* keyPtr = key)
        fixed (T* valuesPtr = values)
        {
            var mdbKey = new MDBValue(key.Length, keyPtr);
            var dataBuffer = stackalloc MDBValue[2];
            dataBuffer[0] = new MDBValue(sizeof(T), (byte*)valuesPtr);
            dataBuffer[1] = new MDBValue(values.Length, null);

            var result = mdb_cursor_put(_handle, ref mdbKey, ref dataBuffer[0], options | CursorPutOptions.MultipleData);
            itemsStored = (int)dataBuffer[1].size;
            return result;
        }
    }

    /// <summary>
    /// Store multiple contiguous fixed-size data elements for a key in a single call. Only for MDB_DUPFIXED.
    /// </summary>
    public MDBResultCode PutMultiple<T>(
        scoped ReadOnlySpan<byte> key,
        scoped ReadOnlySpan<T> values,
        CursorPutOptions options = CursorPutOptions.None)
        where T : unmanaged
        => PutMultiple(key, values, out _, options);

    /// <summary>
    /// Store multiple contiguous fixed-size byte elements for a key in a single call. Only for MDB_DUPFIXED.
    /// </summary>
    public unsafe MDBResultCode PutMultiple(
        scoped ReadOnlySpan<byte> key,
        scoped ReadOnlySpan<byte> contiguousValues,
        int elementSize,
        out int itemsStored,
        CursorPutOptions options = CursorPutOptions.None)
    {
        if (elementSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(elementSize), elementSize, "Element size must be greater than zero.");
        if (contiguousValues.Length % elementSize != 0)
            throw new ArgumentException("Contiguous values length must be an exact multiple of elementSize.", nameof(contiguousValues));

        var count = contiguousValues.Length / elementSize;
        fixed (byte* keyPtr = key)
        fixed (byte* valuesPtr = contiguousValues)
        {
            var mdbKey = new MDBValue(key.Length, keyPtr);
            var dataBuffer = stackalloc MDBValue[2];
            dataBuffer[0] = new MDBValue(elementSize, valuesPtr);
            dataBuffer[1] = new MDBValue(count, null);

            var result = mdb_cursor_put(_handle, ref mdbKey, ref dataBuffer[0], options | CursorPutOptions.MultipleData);
            itemsStored = (int)dataBuffer[1].size;
            return result;
        }
    }

    /// <summary>
    /// Store multiple contiguous fixed-size byte elements for a key in a single call. Only for MDB_DUPFIXED.
    /// </summary>
    public MDBResultCode PutMultiple(
        scoped ReadOnlySpan<byte> key,
        scoped ReadOnlySpan<byte> contiguousValues,
        int elementSize,
        CursorPutOptions options = CursorPutOptions.None)
        => PutMultiple(key, contiguousValues, elementSize, out _, options);

    /// <summary>
    /// Return up to a page of duplicate data items at the current cursor position as a zero-copy byte span. Only for MDB_DUPFIXED.
    /// </summary>
    public MDBResultCode GetMultiple(out ReadOnlySpan<byte> values) =>
        GetMultipleOperation(CursorOperation.GetMultiple, out values);

    /// <summary>
    /// Return up to a page of duplicate data items at the current cursor position as a zero-copy typed span. Only for MDB_DUPFIXED.
    /// </summary>
    public MDBResultCode GetMultiple<T>(out ReadOnlySpan<T> values) where T : unmanaged =>
        GetMultipleOperation(CursorOperation.GetMultiple, out values);

    /// <summary>
    /// Return up to a page of duplicate data items at the next cursor position as a zero-copy byte span. Only for MDB_DUPFIXED.
    /// </summary>
    public MDBResultCode NextMultiple(out ReadOnlySpan<byte> values) =>
        GetMultipleOperation(CursorOperation.NextMultiple, out values);

    /// <summary>
    /// Return up to a page of duplicate data items at the next cursor position as a zero-copy typed span. Only for MDB_DUPFIXED.
    /// </summary>
    public MDBResultCode NextMultiple<T>(out ReadOnlySpan<T> values) where T : unmanaged =>
        GetMultipleOperation(CursorOperation.NextMultiple, out values);

    /// <summary>
    /// Position at previous page and return up to a page of duplicate data items as a zero-copy byte span. Only for MDB_DUPFIXED.
    /// </summary>
    public MDBResultCode PreviousMultiple(out ReadOnlySpan<byte> values) =>
        GetMultipleOperation(CursorOperation.PreviousMultiple, out values);

    /// <summary>
    /// Position at previous page and return up to a page of duplicate data items as a zero-copy typed span. Only for MDB_DUPFIXED.
    /// </summary>
    public MDBResultCode PreviousMultiple<T>(out ReadOnlySpan<T> values) where T : unmanaged =>
        GetMultipleOperation(CursorOperation.PreviousMultiple, out values);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private MDBResultCode GetMultipleOperation(CursorOperation operation, out ReadOnlySpan<byte> values)
    {
        var mdbKey = default(MDBValue);
        var mdbValue = default(MDBValue);
        var result = mdb_cursor_get(_handle, ref mdbKey, ref mdbValue, operation);
        if (result == MDBResultCode.Success)
        {
            _value = mdbValue;
            values = mdbValue.AsSpan();
        }
        else
        {
            _value = default;
            values = default;
        }
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private MDBResultCode GetMultipleOperation<T>(CursorOperation operation, out ReadOnlySpan<T> values) where T : unmanaged
    {
        var result = GetMultipleOperation(operation, out ReadOnlySpan<byte> bytes);
        values = result == MDBResultCode.Success ? LightningCursor.CastFixedValues<T>(bytes) : default;
        return result;
    }

    /// <summary>
    /// Delete the current key/data pair (or all duplicates for the current key when <see cref="CursorDeleteOption.NoDuplicateData"/> is passed).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MDBResultCode Delete(CursorDeleteOption option = CursorDeleteOption.None)
    {
        return mdb_cursor_del(_handle, option);
    }

    /// <summary>
    /// Delete all duplicate data items for the current key. Only for MDB_DUPSORT.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MDBResultCode DeleteDuplicateData() => Delete(CursorDeleteOption.NoDuplicateData);

    /// <summary>
    /// Return count of duplicates for the current key. Only valid for MDB_DUPSORT databases.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly MDBResultCode Count(out long value)
    {
        var result = mdb_cursor_count(_handle, out var count);
        value = checked((long)count);
        return result;
    }

    /// <summary>
    /// Renew this cursor for reuse with its current read-only transaction.
    /// </summary>
    public MDBResultCode Renew() => Renew(Transaction);

    /// <summary>
    /// Renew this cursor for reuse with a read-only transaction referencing the same database handle.
    /// </summary>
    public MDBResultCode Renew(LightningTransaction txn)
    {
        ArgumentNullException.ThrowIfNull(txn);

        if (!txn.IsReadOnly)
            throw new InvalidOperationException("Can't renew cursor on non-readonly transaction");

        var result = mdb_cursor_renew(txn._handle, _handle);
        if (result == MDBResultCode.Success)
        {
            _transaction = txn;
            _key = default;
            _value = default;
        }
        return result;
    }

    /// <summary>
    /// Closes the cursor handle and releases associated native resources.
    /// </summary>
    public void Dispose()
    {
        if (_handle == 0)
            return;

        if (!_database!.Environment.IsOpened)
            throw new InvalidOperationException("A cursor must be disposed before closing the environment");

        // Write-transaction cursors are freed by LMDB in mdb_cursors_close during Prepare, Commit (including failed Commit(Keep)), and Abort.
        var shouldClose = _transaction!.IsReadOnly
            ? _transaction.State is LightningTransactionState.Ready or LightningTransactionState.Reset
            : _transaction.State == LightningTransactionState.Ready && !_transaction.CursorsClosed;

        if (shouldClose)
        {
            mdb_cursor_close(_handle);
        }

        _handle = 0;
        _transaction = null;
        _key = default;
        _value = default;
    }
}

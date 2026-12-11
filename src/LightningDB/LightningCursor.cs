using System;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using static LightningDB.Native.Lmdb;

namespace LightningDB;

/// <summary>
/// Represents a cursor used to navigate and manipulate records within a database in the context of a transaction.
/// </summary>
/// <remarks>
/// A cursor is associated with a specific transaction and database and cannot be used when its database handle
/// is closed or when its transaction has ended (except with <see cref="LightningTransaction.Renew"/>).
///
/// Cursor lifecycle management:
/// - A cursor in a write-transaction can be closed before its transaction ends, and will otherwise be closed when its transaction ends.
/// - A cursor in a read-only transaction must be closed explicitly, before or after its transaction ends.
/// - It can be reused with <see cref="LightningTransaction.Renew"/> before finally closing it.
///
/// Cursors cannot span threads - a cursor handle may only be used by a single thread.
///
/// A cursor maintains a position in the database and can be used for navigation and
/// for operations like insertion, deletion, or retrieval of database records.
/// </remarks>
#if NET5_0_OR_GREATER
[SkipLocalsInit]
#endif
public class LightningCursor : IDisposable
{
    private nint _handle;
    private bool _disposed;

    /// <summary>
    /// Creates new instance of LightningCursor
    /// </summary>
    /// <param name="db">Database</param>
    /// <param name="txn">Transaction</param>
    internal LightningCursor(LightningDatabase db, LightningTransaction txn)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(txn);

        try
        {
            mdb_cursor_open(txn._handle, db._handle, out _handle).ThrowOnError();
        }
        catch
        {
            // A failed constructor must not leave a live finalizer: Database and
            // Transaction are not yet assigned, so Dispose(false) would dereference
            // them on the finalizer thread and abort the process.
            GC.SuppressFinalize(this);
            throw;
        }

        Database = db;
        Transaction = txn;

        // Write-transaction cursors are tracked by LMDB and freed when the transaction ends;
        // closing them from the finalizer thread would race with txn->mt_cursors.
        if (!txn.IsReadOnly)
            GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Cursor's transaction.
    /// </summary>
    public LightningTransaction Transaction { get; private set; }
    /// <summary>
    /// The database that the cursor is associated with.
    /// </summary>
    public LightningDatabase Database { get; }

    /// <summary>
    /// Returns true if the cursor is currently positioned on a named sub-database record in the main database.
    /// </summary>
    public bool IsDatabase => mdb_cursor_is_db(_handle) != 0;

    /// <summary>
    /// Position at specified key, if key is not found index will be positioned to closest match.
    /// </summary>
    /// <param name="key">Key</param>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
    public MDBResultCode Set(byte[] key)
    {
        return Get(CursorOperation.Set, key).resultCode;
    }

    /// <summary>
    /// Position at specified key, if key is not found index will be positioned to closest match.
    /// </summary>
    /// <param name="key">Key</param>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
    public MDBResultCode Set(scoped ReadOnlySpan<byte> key)
    {
        return Get(CursorOperation.Set, key).resultCode;
    }

    /// <summary>
    /// Position at specified key and retrieve its value as a zero-copy span in a single native call.
    /// If the key is not found, the cursor is positioned at the closest match and <paramref name="value"/> is empty.
    /// </summary>
    /// <param name="key">Key</param>
    /// <param name="value">The value at the key when found; otherwise empty.</param>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
    public MDBResultCode Set(scoped ReadOnlySpan<byte> key, out ReadOnlySpan<byte> value)
    {
        var result = SetRaw(key, out var mdbValue);
        value = result == MDBResultCode.Success ? mdbValue.AsSpan() : default;
        return result;
    }

    /// <summary>
    /// Moves to the key and populates Current with the values stored.
    /// </summary>
    /// <param name="key">Key</param>
    /// <returns>Returns <see cref="MDBResultCode"/>, and <see cref="MDBValue"/> key/value</returns>
    public (MDBResultCode resultCode, MDBValue key, MDBValue value) SetKey(byte[] key)
    {
        return Get(CursorOperation.SetKey, key);
    }

    /// <summary>
    /// Moves to the key and populates Current with the values stored.
    /// </summary>
    /// <param name="key">Key</param>
    /// <returns>Returns <see cref="MDBResultCode"/>, and <see cref="MDBValue"/> key/value</returns>
    public (MDBResultCode resultCode, MDBValue key, MDBValue value) SetKey(scoped ReadOnlySpan<byte> key)
    {
        return Get(CursorOperation.SetKey, key);
    }

    /// <summary>
    /// Position at specified key and return both the stored key and value as zero-copy spans in a single native call.
    /// </summary>
    /// <param name="key">Key to seek.</param>
    /// <param name="matchedKey">The stored key when found; otherwise empty.</param>
    /// <param name="value">The stored value when found; otherwise empty.</param>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
    public unsafe MDBResultCode SetKey(scoped ReadOnlySpan<byte> key, out ReadOnlySpan<byte> matchedKey, out ReadOnlySpan<byte> value)
    {
        fixed (byte* keyPtr = key)
        {
            var mdbKey = new MDBValue(key.Length, keyPtr);
            var mdbValue = default(MDBValue);
            var result = mdb_cursor_get(_handle, ref mdbKey, ref mdbValue, CursorOperation.SetKey);
            if (result == MDBResultCode.Success)
            {
                matchedKey = mdbKey.AsSpan();
                value = mdbValue.AsSpan();
            }
            else
            {
                matchedKey = default;
                value = default;
            }
            return result;
        }
    }

    /// <summary>
    /// Position at key/data pair. Only for MDB_DUPSORT
    /// </summary>
    /// <param name="key">Key.</param>
    /// <param name="value">Value</param>
    /// <returns>Returns true if the key/value pair was found.</returns>
    public MDBResultCode GetBoth(byte[] key, byte[] value)
    {
        return Get(CursorOperation.GetBoth, key, value).resultCode;
    }

    /// <summary>
    /// Position at key/data pair. Only for MDB_DUPSORT
    /// </summary>
    /// <param name="key">Key.</param>
    /// <param name="value">Value</param>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
    public MDBResultCode GetBoth(scoped ReadOnlySpan<byte> key, scoped ReadOnlySpan<byte> value)
    {
        return Get(CursorOperation.GetBoth, key, value).resultCode;
    }

    /// <summary>
    /// position at key, nearest data. Only for MDB_DUPSORT
    /// </summary>
    /// <param name="key">Key</param>
    /// <param name="value">Value</param>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
    public MDBResultCode GetBothRange(byte[] key, byte[] value)
    {
        return Get(CursorOperation.GetBothRange, key, value).resultCode;
    }

    /// <summary>
    /// position at key, nearest data. Only for MDB_DUPSORT
    /// </summary>
    /// <param name="key">Key</param>
    /// <param name="value">Value</param>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
    public MDBResultCode GetBothRange(scoped ReadOnlySpan<byte> key, scoped ReadOnlySpan<byte> value)
    {
        return Get(CursorOperation.GetBothRange, key, value).resultCode;
    }

    /// <summary>
    /// Position at key and nearest duplicate data item greater than or equal to <paramref name="value"/>,
    /// returning the matched data item as a zero-copy span in a single native call. Only for MDB_DUPSORT.
    /// </summary>
    /// <param name="key">Key</param>
    /// <param name="value">Lower bound duplicate value to seek.</param>
    /// <param name="matchedValue">The matched duplicate value when found; otherwise empty.</param>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
    public unsafe MDBResultCode GetBothRange(scoped ReadOnlySpan<byte> key, scoped ReadOnlySpan<byte> value, out ReadOnlySpan<byte> matchedValue)
    {
        fixed (byte* keyPtr = key)
        fixed (byte* valPtr = value)
        {
            var mdbKey = new MDBValue(key.Length, keyPtr);
            var mdbValue = new MDBValue(value.Length, valPtr);
            var result = mdb_cursor_get(_handle, ref mdbKey, ref mdbValue, CursorOperation.GetBothRange);
            matchedValue = result == MDBResultCode.Success ? mdbValue.AsSpan() : default;
            return result;
        }
    }

    /// <summary>
    /// Position at first key greater than or equal to specified key.
    /// </summary>
    /// <param name="key">Key</param>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
    public MDBResultCode SetRange(byte[] key)
    {
        return Get(CursorOperation.SetRange, key).resultCode;
    }

    /// <summary>
    /// Position at first key greater than or equal to specified key.
    /// </summary>
    /// <param name="key">Key</param>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
    public MDBResultCode SetRange(scoped ReadOnlySpan<byte> key)
    {
        return Get(CursorOperation.SetRange, key).resultCode;
    }

    /// <summary>
    /// Position at first key greater than or equal to <paramref name="key"/> and return both the matched key
    /// and value as zero-copy spans in a single native call.
    /// </summary>
    /// <param name="key">Lower bound key to seek.</param>
    /// <param name="matchedKey">The first stored key greater than or equal to <paramref name="key"/> when found; otherwise empty.</param>
    /// <param name="value">The value associated with <paramref name="matchedKey"/> when found; otherwise empty.</param>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
    public unsafe MDBResultCode SetRange(scoped ReadOnlySpan<byte> key, out ReadOnlySpan<byte> matchedKey, out ReadOnlySpan<byte> value)
    {
        fixed (byte* keyPtr = key)
        {
            var mdbKey = new MDBValue(key.Length, keyPtr);
            var mdbValue = default(MDBValue);
            var result = mdb_cursor_get(_handle, ref mdbKey, ref mdbValue, CursorOperation.SetRange);
            if (result == MDBResultCode.Success)
            {
                matchedKey = mdbKey.AsSpan();
                value = mdbValue.AsSpan();
            }
            else
            {
                matchedKey = default;
                value = default;
            }
            return result;
        }
    }

    /// <summary>
    /// Position at first key/data item
    /// </summary>
    /// <returns>Returns <see cref="MDBResultCode"/>, and <see cref="MDBValue"/> key/value</returns>
    public (MDBResultCode resultCode, MDBValue key, MDBValue value) First()
    {
        return Get(CursorOperation.First);
    }

    /// <summary>
    /// Position at first data item of current key. Only for MDB_DUPSORT
    /// </summary>
    /// <returns>Returns <see cref="MDBResultCode"/>, and <see cref="MDBValue"/> key/value</returns>
    public (MDBResultCode resultCode, MDBValue key, MDBValue value) FirstDuplicate()
    {
        return Get(CursorOperation.FirstDuplicate);
    }

    /// <summary>
    /// Position at last key/data item
    /// </summary>
    /// <returns>Returns <see cref="MDBResultCode"/>, and <see cref="MDBValue"/> key/value</returns>
    public (MDBResultCode resultCode, MDBValue key, MDBValue value) Last()
    {
        return Get(CursorOperation.Last);
    }

    /// <summary>
    /// Position at last data item of current key. Only for MDB_DUPSORT
    /// </summary>
    /// <returns>Returns <see cref="MDBResultCode"/>, and <see cref="MDBValue"/> key/value</returns>
    public (MDBResultCode resultCode, MDBValue key, MDBValue value) LastDuplicate()
    {
        return Get(CursorOperation.LastDuplicate);
    }

    /// <summary>
    /// Return key/data at current cursor position
    /// </summary>
    /// <returns>Key/data at current cursor position</returns>
    public (MDBResultCode resultCode, MDBValue key, MDBValue value) GetCurrent()
    {
        return Get(CursorOperation.GetCurrent);
    }

    /// <summary>
    /// Position at next data item
    /// </summary>
    /// <returns>Returns <see cref="MDBResultCode"/>, and <see cref="MDBValue"/> key/value</returns>
    public (MDBResultCode resultCode, MDBValue key, MDBValue value) Next()
    {
        return Get(CursorOperation.Next);
    }

    /// <summary>
    /// Position at next data item of current key. Only for MDB_DUPSORT
    /// </summary>
    /// <returns>Returns <see cref="MDBResultCode"/>, and <see cref="MDBValue"/> key/value</returns>
    public (MDBResultCode resultCode, MDBValue key, MDBValue value) NextDuplicate()
    {
        return Get(CursorOperation.NextDuplicate);
    }

    /// <summary>
    /// Position at first data item of next key. Only for MDB_DUPSORT.
    /// </summary>
    /// <returns>Returns <see cref="MDBResultCode"/>, and <see cref="MDBValue"/> key/value</returns>
    public (MDBResultCode resultCode, MDBValue key, MDBValue value) NextNoDuplicate()
    {
        return Get(CursorOperation.NextNoDuplicate);
    }

    /// <summary>
    /// Return up to a page of duplicate data items at the next cursor position. Only for MDB_DUPFIXED.
    /// </summary>
    /// <returns>Returns <see cref="MDBResultCode"/>, empty key, and contiguous fixed-size duplicate values in <c>value</c>.</returns>
    public (MDBResultCode resultCode, MDBValue key, MDBValue value) NextMultiple()
    {
        return Get(CursorOperation.NextMultiple);
    }

    /// <summary>
    /// Return up to a page of duplicate data items at the next cursor position as a zero-copy byte span.
    /// Only for MDB_DUPFIXED.
    /// </summary>
    /// <param name="values">Contiguous bytes of the retrieved duplicate items, or empty if none.</param>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
    public MDBResultCode NextMultiple(out ReadOnlySpan<byte> values)
    {
        var result = NextMultipleRaw(out var mdbValue);
        values = result == MDBResultCode.Success ? mdbValue.AsSpan() : default;
        return result;
    }

    /// <summary>
    /// Return up to a page of duplicate data items at the next cursor position as a zero-copy typed span.
    /// Only for MDB_DUPFIXED.
    /// </summary>
    /// <typeparam name="T">The unmanaged element type matching the fixed duplicate item size.</typeparam>
    /// <param name="values">Span of the retrieved duplicate items, or empty if none.</param>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
    public MDBResultCode NextMultiple<T>(out ReadOnlySpan<T> values) where T : unmanaged
    {
        var result = NextMultiple(out var bytes);
        values = result == MDBResultCode.Success ? CastFixedValues<T>(bytes) : default;
        return result;
    }

    /// <summary>
    /// Position at previous page and return up to a page of duplicate data items. Only for MDB_DUPFIXED.
    /// </summary>
    /// <returns>Returns <see cref="MDBResultCode"/>, empty key, and contiguous fixed-size duplicate values in <c>value</c>.</returns>
    public (MDBResultCode resultCode, MDBValue key, MDBValue value) PreviousMultiple()
    {
        return Get(CursorOperation.PreviousMultiple);
    }

    /// <summary>
    /// Position at previous page and return up to a page of duplicate data items as a zero-copy byte span.
    /// Only for MDB_DUPFIXED.
    /// </summary>
    /// <param name="values">Contiguous bytes of the retrieved duplicate items, or empty if none.</param>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
    public MDBResultCode PreviousMultiple(out ReadOnlySpan<byte> values)
    {
        var result = GetMultipleOperationRaw(CursorOperation.PreviousMultiple, out var mdbValue);
        values = result == MDBResultCode.Success ? mdbValue.AsSpan() : default;
        return result;
    }

    /// <summary>
    /// Position at previous page and return up to a page of duplicate data items as a zero-copy typed span.
    /// Only for MDB_DUPFIXED.
    /// </summary>
    /// <typeparam name="T">The unmanaged element type matching the fixed duplicate item size.</typeparam>
    /// <param name="values">Span of the retrieved duplicate items, or empty if none.</param>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
    public MDBResultCode PreviousMultiple<T>(out ReadOnlySpan<T> values) where T : unmanaged
    {
        var result = PreviousMultiple(out var bytes);
        values = result == MDBResultCode.Success ? CastFixedValues<T>(bytes) : default;
        return result;
    }

    /// <summary>
    /// Position at previous data item.
    /// </summary>
    /// <returns>Returns <see cref="MDBResultCode"/>, and <see cref="MDBValue"/> key/value</returns>
    public (MDBResultCode resultCode, MDBValue key, MDBValue value) Previous()
    {
        return Get(CursorOperation.Previous);
    }

    /// <summary>
    /// Position at previous data item of current key. Only for MDB_DUPSORT.
    /// </summary>
    /// <returns>Returns <see cref="MDBResultCode"/>, and <see cref="MDBValue"/> key/value</returns>
    public (MDBResultCode resultCode, MDBValue key, MDBValue value) PreviousDuplicate()
    {
        return Get(CursorOperation.PreviousDuplicate);
    }

    /// <summary>
    /// Position at last data item of previous key. Only for MDB_DUPSORT.
    /// </summary>
    /// <returns>Returns <see cref="MDBResultCode"/>, and <see cref="MDBValue"/> key/value</returns>
    public (MDBResultCode resultCode, MDBValue key, MDBValue value) PreviousNoDuplicate()
    {
        return Get(CursorOperation.PreviousNoDuplicate);
    }

    private (MDBResultCode resultCode, MDBValue key, MDBValue value) Get(CursorOperation operation)
    {
        var mdbKey = new MDBValue();
        var mdbValue = new MDBValue();
        return (mdb_cursor_get(_handle, ref mdbKey, ref mdbValue, operation), mdbKey, mdbValue);
    }

    private (MDBResultCode resultCode, MDBValue key, MDBValue value) Get(CursorOperation operation, byte[] key)
    {
        ArgumentNullException.ThrowIfNull(key);

        return Get(operation, key.AsSpan());
    }

    private unsafe (MDBResultCode resultCode, MDBValue key, MDBValue value) Get(CursorOperation operation, scoped ReadOnlySpan<byte> key)
    {
        fixed (byte* keyPtr = key)
        {
            var mdbKey = new MDBValue(key.Length, keyPtr);
            var mdbValue = new MDBValue();
            var result = mdb_cursor_get(_handle, ref mdbKey, ref mdbValue, operation);
            return result == MDBResultCode.Success
                ? (result, mdbKey, mdbValue)
                : (result, default, default);
        }
    }

    internal unsafe MDBResultCode SetRaw(scoped ReadOnlySpan<byte> key, out MDBValue value)
    {
        fixed (byte* keyPtr = key)
        {
            var mdbKey = new MDBValue(key.Length, keyPtr);
            value = default;
            return mdb_cursor_get(_handle, ref mdbKey, ref value, CursorOperation.Set);
        }
    }

    internal MDBResultCode NextDuplicateValue(out MDBValue value)
    {
        var mdbKey = default(MDBValue);
        value = default;
        return mdb_cursor_get(_handle, ref mdbKey, ref value, CursorOperation.NextDuplicate);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal MDBResultCode NextRaw(out MDBValue key, out MDBValue value)
    {
        key = default;
        value = default;
        return mdb_cursor_get(_handle, ref key, ref value, CursorOperation.Next);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal MDBResultCode GetMultipleRaw(out MDBValue value) =>
        GetMultipleOperationRaw(CursorOperation.GetMultiple, out value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal MDBResultCode NextMultipleRaw(out MDBValue value) =>
        GetMultipleOperationRaw(CursorOperation.NextMultiple, out value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private MDBResultCode GetMultipleOperationRaw(CursorOperation operation, out MDBValue value)
    {
        var mdbKey = default(MDBValue);
        value = default;
        return mdb_cursor_get(_handle, ref mdbKey, ref value, operation);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static unsafe ReadOnlySpan<T> CastFixedValues<T>(ReadOnlySpan<byte> bytes) where T : unmanaged
    {
        if (bytes.Length % sizeof(T) != 0)
            ThrowMismatchedFixedSize<T>(bytes.Length);
        return MemoryMarshal.Cast<byte, T>(bytes);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static unsafe void ThrowMismatchedFixedSize<T>(int byteLength) where T : unmanaged =>
        throw new InvalidOperationException(
            $"Retrieved duplicate data length ({byteLength} bytes) is not a multiple of sizeof({typeof(T).Name}) ({sizeof(T)} bytes).");

    private (MDBResultCode resultCode, MDBValue key, MDBValue value) Get(CursorOperation operation, byte[] key, byte[] value)
    {
        return Get(operation, key.AsSpan(), value.AsSpan());
    }

    private unsafe (MDBResultCode resultCode, MDBValue key, MDBValue value) Get(CursorOperation operation, scoped ReadOnlySpan<byte> key, scoped ReadOnlySpan<byte> value)
    {
        fixed(byte* keyPtr = key)
        fixed(byte* valPtr = value)
        {
            var mdbKey = new MDBValue(key.Length, keyPtr);
            var mdbValue = new MDBValue(value.Length, valPtr);
            return (mdb_cursor_get(_handle, ref mdbKey, ref mdbValue, operation), mdbKey, mdbValue);
        }
    }

    /// <summary>
    /// Store by cursor.
    /// This function stores key/data pairs into the database. The cursor is positioned at the new item, or on failure usually near it.
    /// Note: Earlier documentation incorrectly said errors would leave the state of the cursor unchanged.
    /// If the function fails for any reason, the state of the cursor will be unchanged.
    /// If the function succeeds and an item is inserted into the database, the cursor is always positioned to refer to the newly inserted item.
    /// </summary>
    /// <param name="key">The key operated on.</param>
    /// <param name="value">The data operated on.</param>
    /// <param name="options">
    /// Options for this operation. This parameter must be set to 0 or one of the values described here.
    ///     CursorPutOptions.Current - overwrite the data of the key/data pair to which the cursor refers with the specified data item. The key parameter must still be provided and must match the current key.
    ///     CursorPutOptions.NoDuplicateData - enter the new key/data pair only if it does not already appear in the database. This flag may only be specified if the database was opened with MDB_DUPSORT. The function will return MDB_KEYEXIST if the key/data pair already appears in the database.
    ///     CursorPutOptions.NoOverwrite - enter the new key/data pair only if the key does not already appear in the database. The function will return MDB_KEYEXIST if the key already appears in the database, even if the database supports duplicates (MDB_DUPSORT).
    ///     CursorPutOptions.ReserveSpace - reserve space for data of the given size, but don't copy the given data. Instead, return a pointer to the reserved space, which the caller can fill in later. This saves an extra memcpy if the data is being generated later.
    ///     CursorPutOptions.AppendData - append the given key/data pair to the end of the database. No key comparisons are performed. This option allows fast bulk loading when keys are already known to be in the correct order. Loading unsorted keys with this flag will cause data corruption.
    ///     CursorPutOptions.AppendDuplicateData - as above, but for sorted dup data.
    /// </param>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
    public MDBResultCode Put(byte[] key, byte[] value, CursorPutOptions options)
    {
        return Put(key.AsSpan(), value.AsSpan(), options);
    }


    /// <summary>
    /// Store by cursor.
    /// This function stores key/data pairs into the database. The cursor is positioned at the new item, or on failure usually near it.
    /// Note: Earlier documentation incorrectly said errors would leave the state of the cursor unchanged.
    /// If the function fails for any reason, the state of the cursor will be unchanged.
    /// If the function succeeds and an item is inserted into the database, the cursor is always positioned to refer to the newly inserted item.
    /// </summary>
    /// <param name="key">The key operated on.</param>
    /// <param name="value">The data operated on.</param>
    /// <param name="options">
    /// Options for this operation. This parameter must be set to 0 or one of the values described here.
    ///     CursorPutOptions.Current - overwrite the data of the key/data pair to which the cursor refers with the specified data item. The key parameter must still be provided and must match the current key.
    ///     CursorPutOptions.NoDuplicateData - enter the new key/data pair only if it does not already appear in the database. This flag may only be specified if the database was opened with MDB_DUPSORT. The function will return MDB_KEYEXIST if the key/data pair already appears in the database.
    ///     CursorPutOptions.NoOverwrite - enter the new key/data pair only if the key does not already appear in the database. The function will return MDB_KEYEXIST if the key already appears in the database, even if the database supports duplicates (MDB_DUPSORT).
    ///     CursorPutOptions.ReserveSpace - reserve space for data of the given size, but don't copy the given data. Instead, return a pointer to the reserved space, which the caller can fill in later. This saves an extra memcpy if the data is being generated later.
    ///     CursorPutOptions.AppendData - append the given key/data pair to the end of the database. No key comparisons are performed. This option allows fast bulk loading when keys are already known to be in the correct order. Loading unsorted keys with this flag will cause data corruption.
    ///     CursorPutOptions.AppendDuplicateData - as above, but for sorted dup data.
    /// </param>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
    public unsafe MDBResultCode Put(scoped ReadOnlySpan<byte> key, scoped ReadOnlySpan<byte> value, CursorPutOptions options)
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
    /// returning a writable <see cref="Span{T}"/> pointing to the reserved database memory.
    /// </summary>
    /// <remarks>
    /// The caller must populate all reserved bytes before the next write operation or the end of the transaction.
    /// The returned span is only valid until the next write operation or the end of the transaction.
    /// Must not be used on databases opened with <see cref="DatabaseOpenFlags.DuplicatesSort"/>.
    /// </remarks>
    /// <param name="key">The key operated on.</param>
    /// <param name="valueSize">The number of bytes to reserve for the value.</param>
    /// <param name="reserved">A writable span over the reserved space when the call succeeds; otherwise empty.</param>
    /// <param name="options">Additional cursor put flags (e.g., <see cref="CursorPutOptions.NoOverwrite"/>, <see cref="CursorPutOptions.Current"/>, or <see cref="CursorPutOptions.AppendData"/>).</param>
    /// <returns>The <see cref="MDBResultCode"/> of the operation.</returns>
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
    /// Store by cursor.
    /// This function stores key/data pairs into the database.
    /// If the function fails for any reason, the state of the cursor will be unchanged.
    /// If the function succeeds and an item is inserted into the database, the cursor is always positioned to refer to the newly inserted item.
    /// </summary>
    /// <param name="key">The key operated on.</param>
    /// <param name="values">The data items operated on.</param>
    /// <remarks>
    /// Prefer <see cref="PutMultiple{T}(ReadOnlySpan{byte}, ReadOnlySpan{T}, CursorPutOptions)"/> or
    /// <see cref="PutMultiple(ReadOnlySpan{byte}, ReadOnlySpan{byte}, int, CursorPutOptions)"/> for zero-copy,
    /// allocation-free multi-value writes.
    /// </remarks>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
    public unsafe MDBResultCode Put(byte[] key, byte[][] values)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(values);

        const int StackAllocateLimit = 256;

        var elementSize = 0;
        if (values.Length > 0)
        {
            ArgumentNullException.ThrowIfNull(values[0], nameof(values));
            elementSize = values[0].Length;
            for (var i = 1; i < values.Length; i++)
            {
                ArgumentNullException.ThrowIfNull(values[i], nameof(values));
                if (values[i].Length != elementSize)
                    throw new ArgumentException(
                        "All values must have the same length when putting multiple values.",
                        nameof(values));
            }
        }

        var overallLength = checked(values.Length * elementSize);

        //the idea here is to gain some perf by stackallocating the buffer to
        //hold the contiguous values
        if (overallLength < StackAllocateLimit)
        {
            Span<byte> contiguousValues = stackalloc byte[overallLength];

            return InnerPutMultiple(_handle, key, values, elementSize, contiguousValues);
        }

        var rentedArray = ArrayPool<byte>.Shared.Rent(overallLength);
        try
        {
            var contiguousValues = rentedArray.AsSpan(0, overallLength);
            return InnerPutMultiple(_handle, key, values, elementSize, contiguousValues);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rentedArray);
        }

        static MDBResultCode InnerPutMultiple(nint handle, byte[] key, byte[][] values, int elementSize, Span<byte> contiguousValuesBuffer)
        {
            FlattenInfo(values, contiguousValuesBuffer);

            fixed (byte* keyPtr = key)
            fixed (byte* contiguousValuesPtr = contiguousValuesBuffer)
            {
                var mdbKey = new MDBValue(key.Length, keyPtr);
                var mdbValue = new MDBValue(elementSize, contiguousValuesPtr);
                var mdbCount = new MDBValue(values.Length, null);

                Span<MDBValue> dataBuffer = stackalloc MDBValue[2] { mdbValue, mdbCount };

                return mdb_cursor_put(handle, ref mdbKey, ref dataBuffer, CursorPutOptions.MultipleData);
            }
        }

        static void FlattenInfo(byte[][] values, Span<byte> targetBuffer)
        {
            var cursor = targetBuffer;

            foreach (var buffer in values)
            {
                buffer.CopyTo(cursor);
                cursor = cursor.Slice(buffer.Length);
            }
        }
    }

    /// <summary>
    /// Store multiple contiguous fixed-size data elements for a key in a single request without intermediate allocations or copies.
    /// May only be used on databases opened with <see cref="DatabaseOpenFlags.DuplicatesFixed"/>.
    /// </summary>
    /// <typeparam name="T">The unmanaged element type.</typeparam>
    /// <param name="key">The key operated on.</param>
    /// <param name="values">Contiguous span of fixed-size values to store.</param>
    /// <param name="itemsStored">The number of elements actually stored by LMDB.</param>
    /// <param name="options">Additional cursor put flags (e.g., <see cref="CursorPutOptions.AppendDuplicateData"/> or <see cref="CursorPutOptions.NoDuplicateData"/>).</param>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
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
    /// Store multiple contiguous fixed-size data elements for a key in a single request without intermediate allocations or copies.
    /// May only be used on databases opened with <see cref="DatabaseOpenFlags.DuplicatesFixed"/>.
    /// </summary>
    /// <typeparam name="T">The unmanaged element type.</typeparam>
    /// <param name="key">The key operated on.</param>
    /// <param name="values">Contiguous span of fixed-size values to store.</param>
    /// <param name="options">Additional cursor put flags (e.g., <see cref="CursorPutOptions.AppendDuplicateData"/> or <see cref="CursorPutOptions.NoDuplicateData"/>).</param>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
    public MDBResultCode PutMultiple<T>(
        scoped ReadOnlySpan<byte> key,
        scoped ReadOnlySpan<T> values,
        CursorPutOptions options = CursorPutOptions.None)
        where T : unmanaged
    {
        return PutMultiple(key, values, out _, options);
    }

    /// <summary>
    /// Store multiple contiguous fixed-size byte elements for a key in a single request without intermediate allocations or copies.
    /// May only be used on databases opened with <see cref="DatabaseOpenFlags.DuplicatesFixed"/>.
    /// </summary>
    /// <param name="key">The key operated on.</param>
    /// <param name="contiguousValues">Contiguous buffer containing <c>contiguousValues.Length / elementSize</c> elements.</param>
    /// <param name="elementSize">The fixed byte size of each element.</param>
    /// <param name="itemsStored">The number of elements actually stored by LMDB.</param>
    /// <param name="options">Additional cursor put flags (e.g., <see cref="CursorPutOptions.AppendDuplicateData"/> or <see cref="CursorPutOptions.NoDuplicateData"/>).</param>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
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
    /// Store multiple contiguous fixed-size byte elements for a key in a single request without intermediate allocations or copies.
    /// May only be used on databases opened with <see cref="DatabaseOpenFlags.DuplicatesFixed"/>.
    /// </summary>
    /// <param name="key">The key operated on.</param>
    /// <param name="contiguousValues">Contiguous buffer containing <c>contiguousValues.Length / elementSize</c> elements.</param>
    /// <param name="elementSize">The fixed byte size of each element.</param>
    /// <param name="options">Additional cursor put flags (e.g., <see cref="CursorPutOptions.AppendDuplicateData"/> or <see cref="CursorPutOptions.NoDuplicateData"/>).</param>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
    public MDBResultCode PutMultiple(
        scoped ReadOnlySpan<byte> key,
        scoped ReadOnlySpan<byte> contiguousValues,
        int elementSize,
        CursorPutOptions options = CursorPutOptions.None)
    {
        return PutMultiple(key, contiguousValues, elementSize, out _, options);
    }

    /// <summary>
    /// Return up to a page of the duplicate data items at the current cursor position. Only for MDB_DUPFIXED.
    /// </summary>
    /// <returns>Returns <see cref="MDBResultCode"/>, empty key, and contiguous fixed-size duplicate values in <c>value</c>.</returns>
    public (MDBResultCode resultCode, MDBValue key, MDBValue value) GetMultiple()
    {
        return Get(CursorOperation.GetMultiple);
    }

    /// <summary>
    /// Return up to a page of the duplicate data items at the current cursor position as a zero-copy byte span.
    /// Only for MDB_DUPFIXED.
    /// </summary>
    /// <param name="values">Contiguous bytes of the retrieved duplicate items, or empty if none.</param>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
    public MDBResultCode GetMultiple(out ReadOnlySpan<byte> values)
    {
        var result = GetMultipleRaw(out var mdbValue);
        values = result == MDBResultCode.Success ? mdbValue.AsSpan() : default;
        return result;
    }

    /// <summary>
    /// Return up to a page of the duplicate data items at the current cursor position as a zero-copy typed span.
    /// Only for MDB_DUPFIXED.
    /// </summary>
    /// <typeparam name="T">The unmanaged element type matching the fixed duplicate item size.</typeparam>
    /// <param name="values">Span of the retrieved duplicate items, or empty if none.</param>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
    public MDBResultCode GetMultiple<T>(out ReadOnlySpan<T> values) where T : unmanaged
    {
        var result = GetMultiple(out var bytes);
        values = result == MDBResultCode.Success ? CastFixedValues<T>(bytes) : default;
        return result;
    }

    /// <summary>
    /// Delete current key/data pair.
    /// This function deletes the key/data pair to which the cursor refers.
    /// </summary>
    /// <param name="option">Options for this operation. This parameter must be set to 0 or one of the values described here.
    ///     MDB_NODUPDATA - delete all of the data items for the current key. This flag may only be specified if the database was opened with MDB_DUPSORT.</param>
    private MDBResultCode Delete(CursorDeleteOption option)
    {
        return mdb_cursor_del(_handle, option);
    }

    /// <summary>
    /// Delete current key/data pair.
    /// This function deletes the key/data range for which duplicates are found.
    /// </summary>
    public MDBResultCode DeleteDuplicateData()
    {
        return Delete(CursorDeleteOption.NoDuplicateData);
    }

    /// <summary>
    /// Delete current key/data pair.
    /// This function deletes the key/data pair to which the cursor refers.
    /// </summary>
    public MDBResultCode Delete()
    {
        return Delete(CursorDeleteOption.None);
    }

    /// <summary>
    /// Renew a cursor handle.
    /// Cursors are associated with a specific transaction and database and may not span threads.
    /// Cursors that are only used in read-only transactions may be re-used, to avoid unnecessary malloc/free overhead.
    /// The cursor may be associated with a new read-only transaction, and referencing the same database handle as it was created with.
    /// </summary>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
    public MDBResultCode Renew()
    {
        return Renew(Transaction);
    }

    /// <summary>
    /// Renew a cursor handle.
    /// Cursors are associated with a specific transaction and database and may not span threads.
    /// Cursors that are only used in read-only transactions may be re-used, to avoid unnecessary malloc/free overhead.
    /// The cursor may be associated with a new read-only transaction, and referencing the same database handle as it was created with.
    /// </summary>
    /// <param name="txn">Transaction to renew in.</param>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
    public MDBResultCode Renew(LightningTransaction txn)
    {
        ArgumentNullException.ThrowIfNull(txn);

        if (!txn.IsReadOnly)
            throw new InvalidOperationException("Can't renew cursor on non-readonly transaction");

        var result = mdb_cursor_renew(txn._handle, _handle);
        if (result == MDBResultCode.Success)
            Transaction = txn;
        return result;
    }

    /// <summary>
    /// Return count of duplicates for current key.
    ///
    /// This call is only valid on databases that support sorted duplicate data items (DatabaseOpenFlags.DuplicatesSort).
    /// </summary>
    /// <param name="value">Output parameter where the duplicate count will be stored.</param>
    /// <returns>Returns <see cref="MDBResultCode"/></returns>
    public MDBResultCode Count(out long value)
    {
        var result = mdb_cursor_count(_handle, out var count);
        value = checked((long)count);
        return result;
    }

    private bool ShouldCloseCursor()
    {
        // For read-only transactions: Reset does not free the native MDB_txn, so closing
        // is safe in Ready or Reset. Once Done/Released, mdb_txn_end has freed MDB_txn;
        // in LMDB 1.0 (MDB_RPAGE_CACHE=1) mdb_cursor_close invokes MDB_CURSOR_UNREF which
        // dereferences mc->mc_txn->mt_env, so we must not call it on a freed transaction.
        // For write transactions: LMDB tracks cursors and frees them in mdb_cursors_close
        // during Prepare, Commit (including failed Commit(Keep)), and Abort, so we must
        // only close explicitly in Ready before any prepare/commit attempt.
        return Transaction.IsReadOnly
            ? Transaction.State is LightningTransactionState.Ready or LightningTransactionState.Reset
            : Transaction.State == LightningTransactionState.Ready && !Transaction.CursorsClosed;
    }

    /// <summary>
    /// Closes the cursor and deallocates all resources associated with it.
    /// </summary>
    /// <param name="disposing">True if called from Dispose.</param>
    private void Dispose(bool disposing)
    {
        if (_disposed)
            return;
        _disposed = true;
        if (!Database.Environment.IsOpened)
            throw new InvalidOperationException("A cursor must be disposed before closing the environment");

        if (!disposing)
        {
            if (Transaction.IsReadOnly)
                throw new InvalidOperationException("The LightningCursor in a read-only transaction must be disposed explicitly.");
            _handle = default;
            return;
        }

        if (ShouldCloseCursor())
        {
            mdb_cursor_close(_handle);
        }
        _handle = default;

        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// A cursor in a write-transaction can be closed before its transaction ends,
    /// and will otherwise be closed when its transaction ends. A cursor in a read-only transaction must be closed explicitly,
    /// before or after its transaction ends. It can be reused with Transaction.Renew() before finally closing it.
    /// </summary>
    public void Dispose()
    {
        Dispose(true);
    }

    ~LightningCursor()
    {
        Dispose(false);
    }
}

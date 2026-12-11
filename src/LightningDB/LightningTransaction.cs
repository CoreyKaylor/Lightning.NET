using System;
#if NET5_0_OR_GREATER
using System.Runtime.CompilerServices;
#endif

using static LightningDB.Native.Lmdb;

namespace LightningDB;

/// <summary>
/// Represents a transaction in the LightningDB environment.
/// Provides methods for managing database operations within the scope of a transaction, including
/// database access, key-value storage, and transaction control (commit, abort, etc.).
/// </summary>
/// <remarks>
/// A transaction and its cursors must only be used by a single thread, and a thread may only 
/// have a single transaction at a time (except for read-only transactions when MDB_NOTLS is in use).
/// 
/// Transactions can be nested to any level. When a parent transaction has active child transactions,
/// it and its cursors may not issue any operations other than Commit and Abort.
/// 
/// Possible errors when creating transactions include:
/// - MDB_PANIC: A fatal error occurred earlier and the environment must be shut down
/// - MDB_MAP_RESIZED: Another process wrote data beyond this environment's mapsize and the map must be resized
/// - MDB_READERS_FULL: A read-only transaction was requested but the reader lock table is full
/// - ENOMEM: Out of memory
/// 
/// Cursors created within a transaction cannot span across transactions.
/// </remarks>
#if NET5_0_OR_GREATER
[SkipLocalsInit]
#endif
public sealed class LightningTransaction : IDisposable
{
    /// <summary>
    /// Default options used to begin new transactions.
    /// </summary>
    public const TransactionBeginFlags DefaultTransactionBeginFlags = TransactionBeginFlags.None;

    internal nint _handle;
    private readonly nint _originalHandle;
    private bool _disposed;

    /// <summary>
    /// Created new instance of LightningTransaction
    /// </summary>
    /// <param name="environment">Environment.</param>
    /// <param name="parent">Parent transaction or null.</param>
    /// <param name="flags">Transaction open options.</param>
    internal LightningTransaction(LightningEnvironment environment, LightningTransaction? parent, TransactionBeginFlags flags)
    {
        Environment = environment ?? throw new ArgumentNullException(nameof(environment));
        ParentTransaction = parent;
        IsReadOnly = (flags & TransactionBeginFlags.ReadOnly) != 0;
        State = LightningTransactionState.Ready;

        var parentHandle = parent?._handle ?? default(nint);
        try
        {
            mdb_txn_begin(environment._handle, parentHandle, flags, out _handle).ThrowOnError();
        }
        catch
        {
            // A failed constructor must not leave a live finalizer: mdb_txn_begin
            // never allocated a transaction, so Dispose(false) would run against
            // an environment that may already be closed by then, throwing on the
            // finalizer thread and aborting the process.
            GC.SuppressFinalize(this);
            throw;
        }
        _originalHandle = _handle;
    }

    /// <summary>
    /// Current transaction state.
    /// </summary>
    public LightningTransactionState State { get; private set; }

    /// <summary>
    /// Begin a child transaction.
    /// </summary>
    /// <param name="beginFlags">Options for a new transaction.</param>
    /// <returns>New child transaction.</returns>
    public LightningTransaction BeginTransaction(TransactionBeginFlags beginFlags = DefaultTransactionBeginFlags)
    {
        return new LightningTransaction(Environment, this, beginFlags);
    }

    /// <summary>
    /// Opens the default (unnamed) database in context of this transaction with default configuration.
    /// </summary>
    /// <param name="closeOnDispose">Close database handle on dispose</param>
    /// <returns>Created database wrapper.</returns>
    public LightningDatabase OpenDatabase(bool closeOnDispose = false)
    {
        return OpenDatabaseImpl(null, DatabaseConfiguration.Default, closeOnDispose);
    }

    /// <summary>
    /// Opens the default (unnamed) database in context of this transaction.
    /// </summary>
    /// <param name="configuration">Database open options.</param>
    /// <param name="closeOnDispose">Close database handle on dispose</param>
    /// <returns>Created database wrapper.</returns>
    public LightningDatabase OpenDatabase(DatabaseConfiguration configuration, bool closeOnDispose = false)
    {
        return OpenDatabaseImpl(null, configuration, closeOnDispose);
    }

    /// <summary>
    /// Opens a named database in context of this transaction with default configuration.
    /// </summary>
    /// <param name="name">Database name.</param>
    /// <param name="closeOnDispose">Close database handle on dispose</param>
    /// <returns>Created database wrapper.</returns>
    public LightningDatabase OpenDatabase(string name, bool closeOnDispose = false)
    {
        return OpenDatabaseImpl(name, DatabaseConfiguration.Default, closeOnDispose);
    }

    /// <summary>
    /// Opens a named database in context of this transaction.
    /// </summary>
    /// <param name="name">Database name.</param>
    /// <param name="configuration">Database open options.</param>
    /// <param name="closeOnDispose">Close database handle on dispose</param>
    /// <returns>Created database wrapper.</returns>
    public LightningDatabase OpenDatabase(string name, DatabaseConfiguration configuration, bool closeOnDispose = false)
    {
        return OpenDatabaseImpl(name, configuration, closeOnDispose);
    }

    private LightningDatabase OpenDatabaseImpl(string? name, DatabaseConfiguration configuration, bool closeOnDispose)
    {
        var db = new LightningDatabase(name, this, configuration, closeOnDispose);
        return db;
    }

    /// <summary>
    /// Drops the database.
    /// </summary>
    public MDBResultCode DropDatabase(LightningDatabase database)
    {
        return database.Drop(this);
    }

    /// <summary>
    /// Truncates all data from the database.
    /// </summary>
    public MDBResultCode TruncateDatabase(LightningDatabase database)
    {
        return database.Truncate(this);
    }

    /// <summary>
    /// Create a cursor.
    /// Cursors are associated with a specific transaction and database and may not span threads.
    /// </summary>
    /// <param name="db">A database.</param>
    public LightningCursor CreateCursor(LightningDatabase db)
    {
        return new LightningCursor(db, this);
    }

    /// <summary>
    /// Create a zero-allocation, stack-scoped cursor.
    /// Prefer this over <see cref="CreateCursor"/> for short-lived cursors used within a single stack frame.
    /// </summary>
    /// <param name="db">A database.</param>
    public LightningValueCursor CreateValueCursor(LightningDatabase db)
    {
        return new LightningValueCursor(db, this);
    }

    /// <summary>
    /// Get value from a database.
    /// </summary>
    /// <param name="db">The database to query.</param>
    /// <param name="key">An array containing the key to look up.</param>
    /// <returns>Requested value's byte array if exists, or null if not.</returns>
    public (MDBResultCode resultCode, MDBValue key, MDBValue value) Get(LightningDatabase db, byte[] key)
    {//argument validation delegated to next call

        return Get(db, key.AsSpan());
    }

    /// <summary>
    /// Get value from a database.
    /// </summary>
    /// <param name="db">The database to query.</param>
    /// <param name="key">A span containing the key to look up.</param>
    /// <returns>Requested value's byte array if exists, or null if not.</returns>
    public unsafe (MDBResultCode resultCode, MDBValue key, MDBValue value) Get(LightningDatabase db, scoped ReadOnlySpan<byte> key)
    {
        ArgumentNullException.ThrowIfNull(db);

        fixed(byte* keyBuffer = key)
        {
            var mdbKey = new MDBValue(key.Length, keyBuffer);

            return (mdb_get(_handle, db._handle, ref mdbKey, out var mdbValue), mdbKey, mdbValue);
        }
    }

    /// <summary>
    /// Get value from a database directly as a <see cref="ReadOnlySpan{T}"/> without returning a key copy.
    /// </summary>
    /// <param name="db">The database to query.</param>
    /// <param name="key">A span containing the key to look up.</param>
    /// <param name="value">The value stored in the database if found; otherwise empty.</param>
    /// <returns>The <see cref="MDBResultCode"/> of the lookup.</returns>
    public unsafe MDBResultCode Get(LightningDatabase db, scoped ReadOnlySpan<byte> key, out ReadOnlySpan<byte> value)
    {
        ArgumentNullException.ThrowIfNull(db);

        fixed (byte* keyBuffer = key)
        {
            var mdbKey = new MDBValue(key.Length, keyBuffer);
            var resultCode = mdb_get(_handle, db._handle, ref mdbKey, out var mdbValue);
            value = resultCode == MDBResultCode.Success ? mdbValue.AsSpan() : default;
            return resultCode;
        }
    }

    /// <summary>
    /// Put data into a database.
    /// </summary>
    /// <param name="db">The database to query.</param>
    /// <param name="key">A span containing the key to look up.</param>
    /// <param name="value">A byte array containing the value found in the database, if it exists.</param>
    /// <param name="options">Operation options (optional).</param>
    public MDBResultCode Put(LightningDatabase db, byte[] key, byte[] value, PutOptions options = PutOptions.None)
    {//argument validation delegated to next call
        return Put(db, key.AsSpan(), value.AsSpan(), options);
    }

    /// <summary>
    /// Put data into a database.
    /// </summary>
    /// <param name="db">Database.</param>
    /// <param name="key">Key byte array.</param>
    /// <param name="value">Value byte array.</param>
    /// <param name="options">Operation options (optional).</param>
    public unsafe MDBResultCode Put(LightningDatabase db, scoped ReadOnlySpan<byte> key, scoped ReadOnlySpan<byte> value, PutOptions options = PutOptions.None)
    {
        ArgumentNullException.ThrowIfNull(db);

        fixed (byte* keyPtr = key)
        fixed (byte* valuePtr = value)
        {
            var mdbKey = new MDBValue(key.Length, keyPtr);
            var mdbValue = new MDBValue(value.Length, valuePtr);

            return mdb_put(_handle, db._handle, ref mdbKey, ref mdbValue, options);
        }
    }

    /// <summary>
    /// Reserve space for a value of the specified size directly in the database without copying input data,
    /// returning a writable <see cref="Span{T}"/> pointing to the reserved database memory.
    /// </summary>
    /// <remarks>
    /// The caller must populate all reserved bytes before the next write operation or the end of the transaction.
    /// The returned span is only valid until the next write operation or the end of the transaction.
    /// Must not be used on databases opened with <see cref="DatabaseOpenFlags.DuplicatesSort"/>.
    /// </remarks>
    /// <param name="db">The database to write to.</param>
    /// <param name="key">A span containing the key to store.</param>
    /// <param name="valueSize">The number of bytes to reserve for the value.</param>
    /// <param name="reserved">A writable span over the reserved space when the call succeeds; otherwise empty.</param>
    /// <param name="options">Additional put flags (e.g., <see cref="PutOptions.NoOverwrite"/> or <see cref="PutOptions.AppendData"/>).</param>
    /// <returns>The <see cref="MDBResultCode"/> of the operation.</returns>
    public unsafe MDBResultCode Reserve(
        LightningDatabase db,
        scoped ReadOnlySpan<byte> key,
        int valueSize,
        out Span<byte> reserved,
        PutOptions options = PutOptions.None)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (valueSize < 0)
            throw new ArgumentOutOfRangeException(nameof(valueSize), valueSize, "Value size cannot be negative.");

        fixed (byte* keyPtr = key)
        {
            var mdbKey = new MDBValue(key.Length, keyPtr);
            var mdbValue = new MDBValue(valueSize, null);

            var result = mdb_put(_handle, db._handle, ref mdbKey, ref mdbValue, options | PutOptions.ReserveSpace);
            reserved = result == MDBResultCode.Success ? mdbValue.AsWritableSpan() : default;
            return result;
        }
    }

    /// <summary>
    /// Delete items from a database.
    /// This function removes key/data pairs from the database.
    /// If the database does not support sorted duplicate data items (MDB_DUPSORT) the data parameter is ignored.
    /// If the database supports sorted duplicates and the data parameter is NULL, all of the duplicate data items for the key will be deleted.
    /// Otherwise, if the data parameter is non-NULL only the matching data item will be deleted.
    /// This function will return MDB_NOTFOUND if the specified key/data pair is not in the database.
    /// </summary>
    /// <param name="db">A database handle returned by mdb_dbi_open()</param>
    /// <param name="key">The key to delete from the database</param>
    /// <param name="value">The data to delete (optional)</param>
    public MDBResultCode Delete(LightningDatabase db, byte[] key, byte[] value)
    {//argument validation delegated to next call
        return Delete(db, key.AsSpan(), value.AsSpan());
    }

    /// <summary>
    /// Delete items from a database.
    /// This function removes key/data pairs from the database.
    /// If the database does not support sorted duplicate data items (MDB_DUPSORT) the data parameter is ignored.
    /// If the database supports sorted duplicates and the data parameter is NULL, all of the duplicate data items for the key will be deleted.
    /// Otherwise, if the data parameter is non-NULL only the matching data item will be deleted.
    /// This function will return MDB_NOTFOUND if the specified key/data pair is not in the database.
    /// </summary>
    /// <param name="db">A database handle returned by mdb_dbi_open()</param>
    /// <param name="key">The key to delete from the database</param>
    /// <param name="value">The data to delete (optional)</param>
    public unsafe MDBResultCode Delete(LightningDatabase db, scoped ReadOnlySpan<byte> key, scoped ReadOnlySpan<byte> value)
    {
        ArgumentNullException.ThrowIfNull(db);

        fixed (byte* keyPtr = key)
        fixed (byte* valuePtr = value)
        {
            var mdbKey = new MDBValue(key.Length, keyPtr);
            if (value.IsEmpty)
            {
                return mdb_del(_handle, db._handle, ref mdbKey, 0);
            }
            var mdbValue = new MDBValue(value.Length, valuePtr);
            return mdb_del(_handle, db._handle, ref mdbKey, ref mdbValue);
        }
    }

    /// <summary>
    /// Delete items from a database.
    /// This function removes key/data pairs from the database.
    /// If the database does not support sorted duplicate data items (MDB_DUPSORT) the data parameter is ignored.
    /// If the database supports sorted duplicates and the data parameter is NULL, all of the duplicate data items for the key will be deleted.
    /// Otherwise, if the data parameter is non-NULL only the matching data item will be deleted.
    /// This function will return MDB_NOTFOUND if the specified key/data pair is not in the database.
    /// </summary>
    /// <param name="db">A database handle returned by mdb_dbi_open()</param>
    /// <param name="key">The key to delete from the database</param>
    public MDBResultCode Delete(LightningDatabase db, byte[] key)
    {
        return Delete(db, key.AsSpan());
    }


    /// <summary>
    /// Delete items from a database.
    /// This function removes key/data pairs from the database.
    /// If the database does not support sorted duplicate data items (MDB_DUPSORT) the data parameter is ignored.
    /// If the database supports sorted duplicates and the data parameter is NULL, all of the duplicate data items for the key will be deleted.
    /// Otherwise, if the data parameter is non-NULL only the matching data item will be deleted.
    /// This function will return MDB_NOTFOUND if the specified key/data pair is not in the database.
    /// </summary>
    /// <param name="db">A database handle returned by mdb_dbi_open()</param>
    /// <param name="key">The key to delete from the database</param>
    public unsafe MDBResultCode Delete(LightningDatabase db, scoped ReadOnlySpan<byte> key)
    {
        ArgumentNullException.ThrowIfNull(db);

        fixed(byte* ptr = key) {
            var mdbKey = new MDBValue(key.Length, ptr);
            return mdb_del(_handle, db._handle, ref mdbKey, 0);
        }
    }

    /// <summary>
    /// Aborts the read-only transaction and resets the transaction handle so it can be
    /// reused after calling <see cref="Renew"/>
    /// </summary>
    /// <remarks>
    /// Resetting a transaction releases any internal locks or resources associated with it without
    /// completely destroying the transaction object. This is more efficient than creating a new
    /// transaction when you need to perform another read operation after completing one.
    ///
    /// After calling Reset, you must call <see cref="Renew"/> before using the transaction again.
    ///
    /// This method can only be called on read-only transactions. For read-write transactions,
    /// you must use <see cref="Commit()"/> or <see cref="Abort"/>.
    ///
    /// This method also releases the reader slot in the lock table, allowing it to be
    /// reused immediately instead of waiting for the environment to close or the thread to terminate.
    /// </remarks>
    public void Reset()
    {
        if (!IsReadOnly)
            throw new InvalidOperationException("Can't reset non-readonly transaction");
        if (ParentTransaction != null)
            throw new InvalidOperationException("Can't reset a child transaction");
        if (State != LightningTransactionState.Ready)
            throw new InvalidOperationException("Transaction is not ready and cannot be reset");

        State = LightningTransactionState.Reset;
        mdb_txn_reset(_handle);
    }

    /// <summary>
    /// Renews a read-only transaction previously released with <see cref="Reset"/>
    /// </summary>
    /// <remarks>
    /// This function refreshes the transaction handle and makes it available for reuse.
    /// It must be called before reusing a read-only transaction that was reset with <see cref="Reset"/>.
    ///
    /// Renewing a transaction is much more efficient than creating a new transaction, as it
    /// reuses the same transaction handle and reader slot.
    ///
    /// This function can only be used on read-only transactions that have been reset.
    ///
    /// After a successful call to Renew, the transaction will be in the Ready state and
    /// can be used for database operations again.
    /// </remarks>
    public MDBResultCode Renew()
    {
        if (!IsReadOnly)
            throw new InvalidOperationException("Can't renew non-readonly transaction");

        if (State != LightningTransactionState.Reset)
            throw new InvalidOperationException("Transaction should be reset first");

        var result = mdb_txn_renew(_handle).ThrowOnError();
        State = LightningTransactionState.Ready;
        return result;
    }

    internal bool CursorsClosed { get; private set; }

    /// <summary>
    /// Prepares all the operations of a transaction as the first phase of a two-phase commit.
    /// </summary>
    /// <remarks>
    /// After a successful prepare, the only legal operations on the transaction are
    /// <see cref="Commit()"/> and <see cref="Abort"/>; the effect of any data operation on a
    /// prepared transaction is undefined. A prepared transaction that was committed can
    /// later be undone with <see cref="LightningEnvironment.RollbackLastTransaction"/>, for
    /// example when a remote participant of the two-phase commit failed to commit.
    /// </remarks>
    public MDBResultCode Prepare()
    {
        if (IsReadOnly)
            throw new InvalidOperationException("Can't prepare a read-only transaction");
        if (ParentTransaction != null)
            throw new InvalidOperationException("Can't prepare a child transaction");
        if (State != LightningTransactionState.Ready)
            throw new InvalidOperationException("Transaction that is not ready cannot be prepared");

        CursorsClosed = true;
        var result = mdb_txn_prepare(_handle);
        State = result == MDBResultCode.Success
            ? LightningTransactionState.Prepared
            : LightningTransactionState.Done;
        return result;
    }

    /// <summary>
    /// Commit all the operations of a transaction into the database.
    /// </summary>
    public MDBResultCode Commit()
    {
        if(State != LightningTransactionState.Ready && State != LightningTransactionState.Prepared)
            throw new InvalidOperationException("Transaction that is not ready cannot be committed");
        if (ParentTransaction != null && ParentTransaction.State != LightningTransactionState.Ready)
        {
            State = ParentTransaction.State;
            return MDBResultCode.BadTxn;
        }

        State = LightningTransactionState.Done;
        return mdb_txn_commit(_handle);
    }

    /// <summary>
    /// Commit all the operations of a transaction into the database using the specified flags.
    /// </summary>
    /// <remarks>
    /// With <see cref="TransactionCommitFlags.Keep"/>, a failed commit leaves the transaction handle
    /// open so the caller can inspect the error before calling <see cref="Abort"/> or <see cref="Dispose()"/>.
    /// Write cursors created on the transaction may already have been closed by LMDB before the failure
    /// occurred and must not be used after a failed commit.
    /// With <see cref="TransactionCommitFlags.Prepare"/>, this performs the first phase of a two-phase
    /// commit (equivalent to <see cref="Prepare"/>, optionally combined with <see cref="TransactionCommitFlags.Keep"/>).
    /// </remarks>
    public MDBResultCode Commit(TransactionCommitFlags flags)
    {
        var isPrepare = (flags & TransactionCommitFlags.Prepare) != 0;
        if (isPrepare)
        {
            if (IsReadOnly)
                throw new InvalidOperationException("Can't prepare a read-only transaction");
            if (ParentTransaction != null)
                throw new InvalidOperationException("Can't prepare a child transaction");
            if (State != LightningTransactionState.Ready)
                throw new InvalidOperationException("Transaction that is not ready cannot be prepared");
        }
        else
        {
            if (State != LightningTransactionState.Ready && State != LightningTransactionState.Prepared)
                throw new InvalidOperationException("Transaction that is not ready cannot be committed");
            if (ParentTransaction != null && ParentTransaction.State != LightningTransactionState.Ready)
            {
                State = ParentTransaction.State;
                return MDBResultCode.BadTxn;
            }
        }

        if (!IsReadOnly)
            CursorsClosed = true;

        var result = mdb_txn_commit2(_handle, flags);
        if (result == MDBResultCode.Success)
        {
            State = isPrepare
                ? LightningTransactionState.Prepared
                : LightningTransactionState.Done;
        }
        else if ((flags & TransactionCommitFlags.Keep) == 0)
        {
            State = LightningTransactionState.Done;
        }

        return result;
    }

    /// <summary>
    /// Abandon all the operations of the transaction instead of saving them.
    /// </summary>
    public void Abort()
    {
        if (State is not (LightningTransactionState.Ready or LightningTransactionState.Prepared or LightningTransactionState.Reset))
            throw new InvalidOperationException("Transaction that is not ready cannot be aborted");
        State = LightningTransactionState.Done;
        mdb_txn_abort(_handle);
    }

    /// <summary>
    /// The number of items in the database.
    /// </summary>
    /// <param name="db">The database we are counting items in.</param>
    /// <returns>The number of items.</returns>
    public long GetEntriesCount(LightningDatabase db)
    {
        mdb_stat(_handle, db._handle, out var stat).ThrowOnError();

        return stat.ms_entries;
    }

    /// <summary>
    /// Retrieve the statistics for the specified database.
    /// </summary>
    /// <param name="db">The database we are interested in.</param>
    /// <returns>The retrieved statistics.</returns>
    public Stats GetStats(LightningDatabase db)
    {
        mdb_stat(_handle, db._handle, out var stat).ThrowOnError();
        return new Stats
        {
            BranchPages = stat.ms_branch_pages,
            BTreeDepth = stat.ms_depth,
            Entries = stat.ms_entries,
            LeafPages = stat.ms_leaf_pages,
            OverflowPages = stat.ms_overflow_pages,
            PageSize = stat.ms_psize
        };
    }

    /// <summary>
    /// Environment in which the transaction was opened.
    /// </summary>
    public LightningEnvironment Environment { get; }

    /// <summary>
    /// Parent transaction of this transaction.
    /// </summary>
    public LightningTransaction? ParentTransaction { get; }

    /// <summary>
    /// Whether this transaction is read-only.
    /// </summary>
    public bool IsReadOnly { get; }

    /// <summary>
    /// Gets the transaction ID.
    /// </summary>
    public nuint Id => mdb_txn_id(_handle);

    /// <summary>
    /// Compares two data items according to the database's key comparison function.
    /// </summary>
    /// <param name="db">The database to use for comparison</param>
    /// <param name="a">First item to compare</param>
    /// <param name="b">Second item to compare</param>
    /// <returns>Negative value if a is less than b, zero if equal, positive if a is greater than b</returns>
    public unsafe int CompareKeys(LightningDatabase db, scoped ReadOnlySpan<byte> a, scoped ReadOnlySpan<byte> b)
    {
        ArgumentNullException.ThrowIfNull(db);

        fixed (byte* aPtr = a)
        fixed (byte* bPtr = b)
        {
            var mdbA = new MDBValue(a.Length, aPtr);
            var mdbB = new MDBValue(b.Length, bPtr);

            return mdb_cmp(_handle, db._handle, ref mdbA, ref mdbB);
        }
    }

    /// <summary>
    /// Compares two data items according to the database's data comparison function.
    /// </summary>
    /// <param name="db">The database to use for comparison</param>
    /// <param name="a">First item to compare</param>
    /// <param name="b">Second item to compare</param>
    /// <returns>Negative value if a is less than b, zero if equal, positive if a is greater than b</returns>
    public unsafe int CompareData(LightningDatabase db, scoped ReadOnlySpan<byte> a, scoped ReadOnlySpan<byte> b)
    {
        ArgumentNullException.ThrowIfNull(db);

        fixed (byte* aPtr = a)
        fixed (byte* bPtr = b)
        {
            var mdbA = new MDBValue(a.Length, aPtr);
            var mdbB = new MDBValue(b.Length, bPtr);

            return mdb_dcmp(_handle, db._handle, ref mdbA, ref mdbB);
        }
    }

    /// <summary>
    /// Dispose this transaction and deallocate all resources associated with it.
    /// </summary>
    /// <param name="disposing">True if called from Dispose.</param>
    private void Dispose(bool disposing)
    {
        if (_disposed)
            return;
        _disposed = true;
        if (!Environment.IsOpened)
            throw new InvalidOperationException("A transaction must be disposed before closing the environment");
        if (State is LightningTransactionState.Ready or LightningTransactionState.Prepared or LightningTransactionState.Reset && Environment.IsOpened)
        {
            Abort();
        }
        State = LightningTransactionState.Released;

        _handle = default;

        if (disposing)
        {
            GC.SuppressFinalize(this);
        }
    }

    /// <summary>
    /// Dispose this transaction and deallocate all resources associated with it.
    /// </summary>
    public void Dispose()
    {
        Dispose(true);
    }

    ~LightningTransaction()
    {
        Dispose(false);
    }

    public override int GetHashCode()
    {
        return _originalHandle.GetHashCode();
    }

    public override bool Equals(object? obj)
    {
        var tran = obj as LightningTransaction;
        return tran != null && _originalHandle.Equals(tran._originalHandle);
    }
}
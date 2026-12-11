using System;
using System.IO;
using static LightningDB.Native.Lmdb;

namespace LightningDB;

/// <summary>
/// Represents a managed environment for lightning-fast database storage and retrieval. Typically, your application
/// will have one instance of LightningEnvironment. Also, it is possible for separate processes to read from the
/// same environment when set to read-only.
/// </summary>
public sealed class LightningEnvironment : IDisposable
{
    private readonly EnvironmentConfiguration _config = new();
    private Native.PageCallbackKeepAlive? _pageCallbacks;
    private bool _disposed;

    internal nint _handle;

    /// <summary>
    /// Creates a new instance of LightningEnvironment with default configuration.
    /// </summary>
    /// <param name="path">Directory for storing database files.</param>
    public LightningEnvironment(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Invalid directory name");

        mdb_env_create(out _handle).ThrowOnError();
        try
        {
            _config.Configure(this);
        }
        catch
        {
            // A failed constructor must not leave a live finalizer (it would throw
            // on the finalizer thread and abort the process) or a native handle leak.
            mdb_env_close(_handle);
            _handle = 0;
            _pageCallbacks?.Dispose();
            _pageCallbacks = null;
            _disposed = true;
            GC.SuppressFinalize(this);
            throw;
        }

        Path = path;
    }

    /// <summary>
    /// Creates a new instance of LightningEnvironment.
    /// </summary>
    /// <param name="path">Directory for storing database files.</param>
    /// <param name="configuration">Configuration for the environment.</param>
    public LightningEnvironment(string path, EnvironmentConfiguration configuration)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Invalid directory name");
        ArgumentNullException.ThrowIfNull(configuration);

        mdb_env_create(out _handle).ThrowOnError();
        try
        {
            _config.AutoReduceMapSizeIn32BitProcess = configuration.AutoReduceMapSizeIn32BitProcess;
            configuration.Configure(this);
        }
        catch
        {
            // A failed constructor must not leave a live finalizer (it would throw
            // on the finalizer thread and abort the process) or a native handle leak.
            mdb_env_close(_handle);
            _handle = 0;
            _pageCallbacks?.Dispose();
            _pageCallbacks = null;
            _disposed = true;
            GC.SuppressFinalize(this);
            throw;
        }

        Path = path;
    }

    /// <summary>
    /// Whether the environment is opened.
    /// </summary>
    public bool IsOpened { get; private set; }

    /// <summary>
    /// Current lmdb version.
    /// </summary>
    public LightningVersionInfo Version => LightningVersionInfo.Get();


    /// <summary>
    /// Gets or Sets the size of the memory map to use for this environment.
    /// The size of the memory map is also the maximum size of the database.
    /// The size should be a multiple of the OS page size.
    /// The default is 10485760 bytes.
    /// </summary>
    /// <remarks>
    /// The value should be chosen as large as possible, to accommodate future growth of the database.
    /// This function may only be called before the environment is opened.
    /// The size may be changed by closing and reopening the environment.
    /// Any attempt to set a size smaller than the space already consumed by the environment will be silently changed to the current size of the used space.
    /// </remarks>
    public long MapSize
    {
        get => IsOpened ? Info.MapSize : _config.MapSize;
        set
        {
            if (value < 0)
                throw new ArgumentOutOfRangeException(nameof(value), value, "MapSize cannot be negative");

            // Passing 0 on an opened environment adopts the persisted map size (e.g. after MDB_MAP_RESIZED),
            // so only short-circuit identical non-zero values.
            if (value != 0 && value == MapSize)
                return;

            var effectiveSize = _config.AutoReduceMapSizeIn32BitProcess && IntPtr.Size == 4
                ? Math.Min(value, int.MaxValue)
                : value;

            mdb_env_set_mapsize(_handle, effectiveSize).ThrowOnError();
            _config.MapSize = effectiveSize;
        }
    }

    /// <summary>
    /// Gets or sets the maximum number of threads/reader slots for the environment.
    /// </summary>
    /// <remarks>
    /// This defines the number of slots in the lock table that is used to track readers in the
    /// environment. The default is 126. Starting a read-only transaction normally ties a lock table
    /// slot to the current thread until the environment closes or the thread exits. If
    /// <see cref="LightningTransaction.Reset"/> is called on the transaction, the slot can be reused immediately.
    ///
    /// This function may only be called before the environment is opened.
    ///
    /// If this function is never called, the default value will be used.
    ///
    /// Note that the lock table size is also the maximum number of concurrent read-only transactions
    /// that can be in progress at once. Any attempt to start a read-only transaction when the lock
    /// table is full will result in an MDB_READERS_FULL error.
    /// </remarks>
    public int MaxReaders
    {
        get
        {
            mdb_env_get_maxreaders(_handle, out var readers).ThrowOnError();
            return (int) readers;
        }
        set
        {
            if (IsOpened)
                throw new InvalidOperationException("Can't change MaxReaders of opened environment");

            mdb_env_set_maxreaders(_handle, (uint)value).ThrowOnError();

            _config.MaxReaders = value;
        }
    }

    /// <summary>
    /// Set the maximum number of named databases for the environment.
    /// This function is only needed if multiple databases will be used in the environment.
    /// Simpler applications that use the environment as a single unnamed database can ignore this option.
    /// This function may only be called before the environment is opened.
    /// </summary>
    public int MaxDatabases
    {
        get => _config.MaxDatabases;
        set
        {
            if (IsOpened)
                throw new InvalidOperationException("Can't change MaxDatabases of opened environment");

            if (value == _config.MaxDatabases)
                return;

            mdb_env_set_maxdbs(_handle, (uint)value).ThrowOnError();

            _config.MaxDatabases = value;
        }
    }

    /// <summary>
    /// Gets or sets the database page size in bytes, a power of 2 from 512 to 65536.
    /// Zero (the default) uses the operating system page size.
    /// This may only be set before the environment is opened; the page size is stored
    /// persistently in the environment when it is first created.
    /// </summary>
    public int PageSize
    {
        get => _config.PageSize;
        set
        {
            if (IsOpened)
                throw new InvalidOperationException("Can't change PageSize of opened environment");

            if (value < 512 || value > 65536 || (value & (value - 1)) != 0)
                throw new ArgumentOutOfRangeException(nameof(value), value,
                    "PageSize must be a power of 2 from 512 to 65536");

            mdb_env_set_pagesize(_handle, value).ThrowOnError();

            _config.PageSize = value;
        }
    }

    internal void ConfigurePageCallbacks(EncryptionConfiguration? encryption, LightningChecksum? checksum)
    {
        var nativeCipher = encryption?.Cipher is NativeChaCha20Poly1305Cipher;
        var nativeChecksum = checksum is NativeBlake2bChecksum;
        if (nativeCipher || nativeChecksum)
        {
#if !NET8_0_OR_GREATER
            // The netstandard2.0 asset never runs on browser-wasm.
            throw new PlatformNotSupportedException(
                "NativeChaCha20Poly1305Cipher and NativeBlake2bChecksum execute inside the native library and are only supported on browser-wasm. " +
                "Use a custom LightningCipher/LightningChecksum implementation on other platforms.");
#else
            if (!OperatingSystem.IsBrowser())
                throw new PlatformNotSupportedException(
                    "NativeChaCha20Poly1305Cipher and NativeBlake2bChecksum execute inside the native library and are only supported on browser-wasm. " +
                    "Use AesGcmCipher/Sha256Checksum (or a custom implementation) on other platforms.");
            if (encryption is not null && !nativeCipher)
                throw new NotSupportedException(
                    "Managed ciphers cannot be combined with NativeBlake2bChecksum on browser-wasm; use NativeChaCha20Poly1305Cipher.");
            if (nativeCipher && checksum is not null && !nativeChecksum)
                throw new NotSupportedException(
                    "Managed checksums cannot be combined with NativeChaCha20Poly1305Cipher on browser-wasm; use NativeBlake2bChecksum.");

            if (encryption is not null)
            {
                if (encryption.Key.Length != NativeChaCha20Poly1305Cipher.KeySize)
                    throw new ArgumentException(
                        $"NativeChaCha20Poly1305Cipher requires a {NativeChaCha20Poly1305Cipher.KeySize}-byte key.");
                // The native library copies the key at set time and frees it on env close,
                // so no keep-alive or unmanaged copy is needed.
                lmdb_setup_encryption(_handle, ref encryption.Key[0], encryption.Key.Length,
                    nativeChecksum ? 1 : 0).ThrowOnError();
            }
            else
            {
                lmdb_setup_checksum(_handle).ThrowOnError();
            }
            return;
#endif
        }

        _pageCallbacks = new Native.PageCallbackKeepAlive(encryption, checksum);
        _pageCallbacks.Install(_handle);
    }

    /// <summary>
    /// Get statistics about the LMDB environment.
    /// </summary>
    public Stats EnvironmentStats
    {
        get
        {
            mdb_env_stat(_handle, out var nativeStat).ThrowOnError();
            return new Stats
            {
                BranchPages = nativeStat.ms_branch_pages,
                BTreeDepth = nativeStat.ms_depth,
                Entries = nativeStat.ms_entries,
                LeafPages = nativeStat.ms_leaf_pages,
                OverflowPages = nativeStat.ms_overflow_pages,
                PageSize = nativeStat.ms_psize
            };
        }
    }

    /// <summary>
    /// Gets information about the LMDB environment.
    /// </summary>
    public EnvironmentInfo Info
    {
        get
        {
            mdb_env_info(_handle, out var nativeInfo).ThrowOnError();
            return new EnvironmentInfo
            {
                MapSize = nativeInfo.me_mapsize,
                LastPageNumber = nativeInfo.me_last_pgno,
                LastTransactionId = nativeInfo.me_last_txnid
            };
        }
    }

    /// <summary>
    /// Gets the maximum size of keys and MDB_DUPSORT data we can write.
    /// </summary>
    /// <remarks>
    /// This is the maximum size for a key in a database, or the data for a
    /// database with MDB_DUPSORT. This property returns a size in bytes.
    /// Attempting to write keys or data larger than this size will result
    /// in an MDB_BAD_VALSIZE error.
    /// </remarks>
    public int MaxKeySize
    {
        get
        {
            EnsureOpened();
            return mdb_env_get_maxkeysize(_handle);
        }
    }

    /// <summary>
    /// Directory path to store database files.
    /// </summary>
    public string Path { get; }

    /// <summary>
    /// Open the environment.
    /// </summary>
    public void Open(EnvironmentOpenFlags openFlags = EnvironmentOpenFlags.None, UnixAccessMode accessMode = UnixAccessMode.Default)
    {
        if(IsOpened)
            throw new InvalidOperationException("Environment is already opened.");

        if (!openFlags.HasFlag(EnvironmentOpenFlags.NoSubDir) && !Directory.Exists(Path))
            Directory.CreateDirectory(Path);

        try
        {
            mdb_env_open(_handle, Path, openFlags, accessMode).ThrowOnError();
        }
        catch(Exception ex)
        {
            throw new LightningException($"Failed to open environment at path {Path}", ex);
        }

        IsOpened = true;
    }

    /// <summary>
    /// Create a top-level transaction for use with the environment.
    /// The transaction handle may be discarded using Abort() or Commit().
    /// Note:
    /// Transactions may not span threads; a transaction must only be used by a single thread. Also, a thread may only have a single transaction.
    /// Cursors may not span transactions; each cursor must be opened and closed within a single transaction.
    /// </summary>
    /// <param name="beginFlags">
    /// Special options for this transaction.
    /// </param>
    /// <returns>
    /// New LightningTransaction
    /// </returns>
    public LightningTransaction BeginTransaction(TransactionBeginFlags beginFlags = LightningTransaction.DefaultTransactionBeginFlags)
    {
        return BeginTransactionImpl(null, beginFlags);
    }

    /// <summary>
    /// Create a nested transaction for use with the environment.
    /// The transaction handle may be discarded using Abort() or Commit().
    /// Note:
    /// Transactions may not span threads; a transaction must only be used by a single thread. Also, a thread may only have a single transaction.
    /// Cursors may not span transactions; each cursor must be opened and closed within a single transaction.
    /// </summary>
    /// <param name="parent">
    /// The parent transaction. The new transaction will be a nested transaction.
    /// Transactions may be nested to any level.
    /// A parent transaction may not issue any other operations besides BeginTransaction, Abort, or Commit while it has active child transactions.
    /// </param>
    /// <param name="beginFlags">
    /// Special options for this transaction.
    /// </param>
    /// <returns>
    /// New LightningTransaction
    /// </returns>
    public LightningTransaction BeginTransaction(LightningTransaction parent, TransactionBeginFlags beginFlags = LightningTransaction.DefaultTransactionBeginFlags)
    {
        return BeginTransactionImpl(parent, beginFlags);
    }

    private LightningTransaction BeginTransactionImpl(LightningTransaction? parent, TransactionBeginFlags beginFlags)
    {
        if (!IsOpened)
            throw new InvalidOperationException("Environment must be opened before starting a transaction");

        return new LightningTransaction(this, parent, beginFlags);
    }

    /// <summary>
    /// Copy an MDB environment to the specified path.
    /// This function may be used to make a backup of an existing environment.
    /// </summary>
    /// <param name="path">The directory in which the copy will reside. This directory must already exist and be writable but must otherwise be empty.</param>
    /// <param name="compact">Omit empty pages when copying.</param>
    /// <remarks>
    /// This call can trigger a significant file size growth if run in parallel with write transactions,
    /// because it employs a read-only transaction. If the environment has a large proportion of
    /// free pages, this can cause the backup to be larger than the actual data set.
    ///
    /// It is possible to run this function with writeable transactions in progress. The copy will be
    /// a consistent snapshot of the environment at the time the copy is made, using a read-only transaction.
    ///
    /// When the compact parameter is true (using the MDB_CP_COMPACT flag), the copy will omit free pages
    /// and use smaller page sizes when possible, resulting in a smaller data file.
    /// </remarks>
    public MDBResultCode CopyTo(string path, bool compact = false)
    {
        EnsureOpened();

        var flags = compact
            ? EnvironmentCopyFlags.Compact
            : EnvironmentCopyFlags.None;

        return mdb_env_copy2(_handle, path, flags);
    }

    /// <summary>
    /// Flush the data buffers to disk.
    /// Data is always written to disk when LightningTransaction.Commit is called, but the operating system may keep it buffered.
    /// MDB always flushes the OS buffers upon commit as well, unless the environment was opened with EnvironmentOpenFlags.NoSync or in part EnvironmentOpenFlags.NoMetaSync.
    /// </summary>
    /// <param name="force">If true, force a synchronous flush. Otherwise if the environment has the EnvironmentOpenFlags.NoSync flag set the flushes will be omitted, and with MDB_MAPASYNC they will be asynchronous.</param>
    /// <remarks>
    /// This call is not needed if your code does not care if/when data is physically written to the disk.
    /// It is the application's responsibility to ensure the persistence of critical data. The
    /// actual decision to use synchronous or asynchronous flushes typically depends on:
    ///
    /// - Safety: Synchronous flushes guarantee that data has been written to disk before continuing.
    /// - Performance: Asynchronous flushes allow the OS to schedule disk writes optimally, which can be much faster.
    ///
    /// If your environment was opened with <see cref="EnvironmentOpenFlags.NoSync"/>, calling Flush(false) will have no effect,
    /// while Flush(true) will still force a synchronous flush.
    ///
    /// If your environment was opened with <see cref="EnvironmentOpenFlags.MapAsync"/>, calling Flush(false) will perform an
    /// asynchronous flush, while Flush(true) will still force a synchronous flush.
    ///
    /// Even when this method is not called, the data will be persisted to disk when the OS flushes
    /// its buffers or when the environment is closed properly.
    /// </remarks>
    public MDBResultCode Flush(bool force)
    {
        return mdb_env_sync(_handle, force);
    }

    /// <summary>
    /// Gets or sets the environment flags.
    /// When setting flags, they will be either set or cleared based on the value.
    /// This is a direct wrapper around the mdb_env_get_flags and mdb_env_set_flags functions.
    /// </summary>
    /// <remarks>
    /// Only certain flags can be changed after the environment is opened:
    /// <list type="bullet">
    ///   <item><description>NoSync</description></item>
    ///   <item><description>NoMetaSync</description></item>
    ///   <item><description>MapAsync</description></item>
    ///   <item><description>NoReadAhead</description></item>
    ///   <item><description>NoMemoryInitialization</description></item>
    /// </list>
    /// </remarks>
    public EnvironmentOpenFlags Flags
    {
        get
        {
            EnsureOpened();
            mdb_env_get_flags(_handle, out var flags).ThrowOnError();
            return (EnvironmentOpenFlags)flags;
        }
        set
        {
            EnsureOpened();

            // Get current flags
            mdb_env_get_flags(_handle, out var currentFlags).ThrowOnError();

            // Determine which flags to turn on and which to turn off by converting to uint
            var newFlags = (uint)value;
            var oldFlags = currentFlags;

            var flagsToEnable = newFlags & ~oldFlags;   // Flags in new value but not in current
            var flagsToDisable = oldFlags & ~newFlags;  // Flags in current but not in new value

            // Turn on new flags
            if (flagsToEnable != 0)
            {
                mdb_env_set_flags(_handle, flagsToEnable, true).ThrowOnError();
            }

            // Turn off removed flags
            if (flagsToDisable != 0)
            {
                mdb_env_set_flags(_handle, flagsToDisable, false).ThrowOnError();
            }
        }
    }

    /// <summary>
    /// Checks for stale readers in the environment and cleans them up.
    /// </summary>
    /// <returns>The number of stale readers that were cleared</returns>
    /// <remarks>
    /// Reader slots are tied to a thread for the lifetime of a transaction, but if a thread
    /// terminates abnormally while a transaction is active, the slot remains "owned" by the thread
    /// and is unavailable for reuse. This function identifies such stale readers and makes their
    /// slots available for reuse.
    ///
    /// This function should be called periodically in long-running applications or when
    /// BeginTransaction returns <see cref="MDBResultCode.ReadersFull"/>.
    ///
    /// Readers don't use any locks, so stale readers won't cause writers to wait. However, they do
    /// take up reader slots which could prevent other processes from starting read transactions.
    /// </remarks>
    public int CheckStaleReaders()
    {
        EnsureOpened();
        var result = mdb_reader_check(_handle, out var deadReaders);
        if (result != 0)
            throw new LightningException($"Failed to check stale readers", result);
        return deadReaders;
    }

    /// <summary>
    /// Gets a read access FileStream for the environment's file descriptor.
    /// </summary>
    /// <returns>A FileStream that wraps the environment's file descriptor</returns>
    public FileStream GetFileStream()
    {
        EnsureOpened();

        // Get the raw file descriptor
        mdb_env_get_fd(_handle, out var fd).ThrowOnError();

        // Create a SafeFileHandle from the file descriptor
        // Note: We set ownsHandle to false because LMDB owns the file descriptor
        var safeHandle = new Microsoft.Win32.SafeHandles.SafeFileHandle(fd, ownsHandle: false);

        // Create a FileStream from the SafeFileHandle
        return new FileStream(safeHandle, FileAccess.Read);
    }

    /// <summary>
    /// Copies an LMDB environment to the specified FileStream.
    /// This method accepts a standard .NET FileStream and extracts the file descriptor.
    /// </summary>
    /// <param name="fileStream">The FileStream to write to</param>
    /// <param name="compact">Whether to compact the environment during copy</param>
    /// <returns>A result code indicating success or failure</returns>
    /// <exception cref="ArgumentNullException">Thrown when fileStream is null</exception>
    /// <exception cref="ArgumentException">Thrown when the FileStream is not writable</exception>
    /// <exception cref="NotSupportedException">Thrown when the platform doesn't support getting file handles from FileStream</exception>
    public MDBResultCode CopyToStream(FileStream fileStream, bool compact = false)
    {
        ArgumentNullException.ThrowIfNull(fileStream);

        if (!fileStream.CanWrite)
            throw new ArgumentException("FileStream must be writable", nameof(fileStream));

        EnsureOpened();

        fileStream.Flush();

        // Get the SafeFileHandle from the FileStream
        var safeHandle = fileStream.SafeFileHandle;
        if (safeHandle == null || safeHandle.IsInvalid)
            throw new ArgumentException("Invalid file handle from FileStream", nameof(fileStream));

        var addedRef = false;
        try
        {
            safeHandle.DangerousAddRef(ref addedRef);
            var fd = safeHandle.DangerousGetHandle();

            return compact
                ? mdb_env_copyfd2(_handle, fd, EnvironmentCopyFlags.Compact)
                : mdb_env_copyfd(_handle, fd);
        }
        finally
        {
            if (addedRef)
                safeHandle.DangerousRelease();
        }
    }

    /// <summary>
    /// Rolls back the last committed transaction in the environment, for example when a
    /// remote participant of a two-phase commit (see <see cref="LightningTransaction.Prepare"/>)
    /// successfully prepared but failed to commit.
    /// </summary>
    /// <param name="transactionId">The ID of the transaction to roll back, obtained from
    /// <see cref="LightningTransaction.Id"/> of that transaction or
    /// <see cref="Info"/>.LastTransactionId</param>
    /// <returns><see cref="MDBResultCode.Success"/> on success;
    /// <see cref="MDBResultCode.CantRollback"/> when a rollback was already performed
    /// (only the single last transaction can be rolled back) or when the ID doesn't
    /// match the last committed transaction</returns>
    /// <remarks>
    /// The rollback takes effect immediately in the running environment. As of LMDB 1.0,
    /// at least one write transaction must be committed after a rollback before the
    /// environment is closed, otherwise the environment cannot be reopened.
    /// </remarks>
    public MDBResultCode RollbackLastTransaction(ulong transactionId)
    {
        EnsureOpened();
        return mdb_env_rollback(_handle, (nuint)transactionId);
    }

    /// <summary>
    /// Dumps pages newer than the given transaction ID to a new file at the specified path,
    /// creating an incremental backup. Capture <see cref="Info"/>.LastTransactionId at the
    /// time of the previous (full or incremental) backup and pass it here.
    /// </summary>
    /// <param name="path">The file in which the incremental dump will reside; must not already exist</param>
    /// <param name="sinceTransactionId">Dump pages newer than this transaction ID; must be greater than zero</param>
    /// <returns>A result code indicating success or failure</returns>
    public MDBResultCode IncrementalCopyTo(string path, ulong sinceTransactionId)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (sinceTransactionId == 0)
            throw new ArgumentOutOfRangeException(nameof(sinceTransactionId),
                "sinceTransactionId must be greater than zero; use CopyTo for a full backup");

        EnsureOpened();

        return mdb_env_incr_dump(_handle, path, (nuint)sinceTransactionId);
    }

    /// <summary>
    /// Dumps pages newer than the given transaction ID to the specified FileStream,
    /// creating an incremental backup. Capture <see cref="Info"/>.LastTransactionId at the
    /// time of the previous (full or incremental) backup and pass it here.
    /// </summary>
    /// <param name="fileStream">The FileStream to write to</param>
    /// <param name="sinceTransactionId">Dump pages newer than this transaction ID; must be greater than zero</param>
    /// <returns>A result code indicating success or failure</returns>
    public MDBResultCode IncrementalCopyToStream(FileStream fileStream, ulong sinceTransactionId)
    {
        ArgumentNullException.ThrowIfNull(fileStream);
        if (!fileStream.CanWrite)
            throw new ArgumentException("FileStream must be writable", nameof(fileStream));
        if (sinceTransactionId == 0)
            throw new ArgumentOutOfRangeException(nameof(sinceTransactionId),
                "sinceTransactionId must be greater than zero; use CopyToStream for a full backup");

        EnsureOpened();

        fileStream.Flush();

        var safeHandle = fileStream.SafeFileHandle;
        if (safeHandle == null || safeHandle.IsInvalid)
            throw new ArgumentException("Invalid file handle from FileStream", nameof(fileStream));

        var addedRef = false;
        try
        {
            safeHandle.DangerousAddRef(ref addedRef);
            return mdb_env_incr_dumpfd(_handle, safeHandle.DangerousGetHandle(), (nuint)sinceTransactionId);
        }
        finally
        {
            if (addedRef)
                safeHandle.DangerousRelease();
        }
    }

    /// <summary>
    /// Applies an incremental dump produced by <see cref="IncrementalCopyTo"/> or
    /// <see cref="IncrementalCopyToStream"/> to this environment.
    /// </summary>
    /// <param name="fileStream">The FileStream to read the incremental dump from</param>
    /// <returns>A result code indicating success or failure</returns>
    /// <remarks>
    /// No other operations may run on the environment while the load is in progress, and
    /// the environment must be closed and reopened afterwards before the loaded data is
    /// visible (mirroring the behavior of the mdb_load -i tool, which opens the
    /// environment solely for the load).
    /// </remarks>
    public MDBResultCode LoadIncrementalFromStream(FileStream fileStream)
    {
        ArgumentNullException.ThrowIfNull(fileStream);
        if (!fileStream.CanRead)
            throw new ArgumentException("FileStream must be readable", nameof(fileStream));

        EnsureOpened();

        var safeHandle = fileStream.SafeFileHandle;
        if (safeHandle == null || safeHandle.IsInvalid)
            throw new ArgumentException("Invalid file handle from FileStream", nameof(fileStream));

        var addedRef = false;
        try
        {
            safeHandle.DangerousAddRef(ref addedRef);
            return mdb_env_incr_loadfd(_handle, safeHandle.DangerousGetHandle());
        }
        finally
        {
            if (addedRef)
                safeHandle.DangerousRelease();
        }
    }

    private void EnsureOpened()
    {
        if (!IsOpened)
            throw new InvalidOperationException("Environment should be opened");
    }

    /// <summary>
    /// Disposes the environment and deallocates all resources associated with it.
    /// </summary>
    /// <param name="disposing">True if called from Dispose.</param>
    private void Dispose(bool disposing)
    {
        if (_disposed)
            return;
        _disposed = true;

        if(!disposing)
            throw new InvalidOperationException("The LightningEnvironment was not disposed and cannot be reliably dealt with from the finalizer");

        if (_handle != 0)
        {
            mdb_env_close(_handle);
            _handle = 0;
        }
        IsOpened = false;

        //must outlive mdb_env_close: native code may invoke the page callbacks
        //and read the key memory until the environment is closed
        _pageCallbacks?.Dispose();
        _pageCallbacks = null;

        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Dispose the environment and release the memory map.
    /// Only a single thread may call this function. All transactions, databases, and cursors must already be closed before calling this function.
    /// Attempts to use any such handles after calling this function will cause a SIGSEGV.
    /// The environment handle will be freed and must not be used again after this call.
    /// </summary>
    public void Dispose()
    {
        Dispose(true);
    }

    ~LightningEnvironment()
    {
        Dispose(false);
    }
}

using System;

namespace LightningDB;

/// <summary>
/// Options for <see cref="LightningTransaction.Commit(TransactionCommitFlags)"/>.
/// </summary>
[Flags]
public enum TransactionCommitFlags
{
    /// <summary>
    /// Normal commit behavior. The transaction handle is freed whether the commit succeeds or fails.
    /// </summary>
    None = 0,

    /// <summary>
    /// MDB_TXN_KEEP. Normal behavior if the commit succeeds. On failure, the transaction handle
    /// is kept alive instead of being automatically aborted, and must be freed using
    /// <see cref="LightningTransaction.Abort"/> or <see cref="LightningTransaction.Dispose()"/>.
    /// </summary>
    Keep = 0x40,

    /// <summary>
    /// MDB_TXN_PREPARE. Prepare to commit (first phase of a two-phase commit), equivalent to
    /// <see cref="LightningTransaction.Prepare"/>.
    /// </summary>
    Prepare = 0x80
}

using System;
using Shouldly;
using static System.Text.Encoding;

namespace LightningDB.Tests;

public class DatabaseTests : TestBase
{
    
    public void database_should_be_created()
    {
        using var env = CreateEnvironment();
        const string dbName = "test";
        env.MaxDatabases = 2;
        env.Open();
        using (var txn = env.BeginTransaction())
        using (txn.OpenDatabase(dbName, new DatabaseConfiguration { Flags = DatabaseOpenFlags.Create }))
        {
            txn.Commit();
        }
        using (var txn = env.BeginTransaction())
        using (var db = txn.OpenDatabase(dbName, new DatabaseConfiguration { Flags = DatabaseOpenFlags.None }))
        {
            db.IsReleased.ShouldBeFalse();
            txn.Commit();
        }
    }

    public void database_should_be_closed()
    {
        using var env = CreateEnvironment();
        env.Open();
        using var txn = env.BeginTransaction();
        var db = txn.OpenDatabase();

        db.Dispose();

        db.IsOpened.ShouldBeFalse();
    }

    public void database_from_committed_transaction_should_be_accessible()
    {
        using var env = CreateEnvironment();
        env.Open();

        LightningDatabase db;
        using (var committed = env.BeginTransaction())
        {
            db = committed.OpenDatabase();
            committed.Commit();
        }

        using (db)
        using (var txn = env.BeginTransaction())
        {
            txn.Put(db, "key", 1.ToString());
            txn.Commit();
        }
    }

    public void named_database_name_exists_in_master()
    {
        using var env = CreateEnvironment();
        env.MaxDatabases = 2;
        env.Open();

        using (var tx = env.BeginTransaction())
        {
            using var db = tx.OpenDatabase("customdb", new DatabaseConfiguration {Flags = DatabaseOpenFlags.Create});
            tx.Commit();
        }
        using (var tx = env.BeginTransaction())
        {
            using var db = tx.OpenDatabase();
            using (var cursor = tx.CreateCursor(db))
            {
                cursor.Next();
                //LMDB 1.0 stores DBI names with their NUL terminator
                UTF8.GetString(cursor.GetCurrent().key.CopyToNewArray()).TrimEnd('\0')
                    .ShouldBe("customdb");
            }
        }
    }

    public void readonly_transaction_opened_databases_dont_get_reused()
    {
        //This is here to assert that previous issues with the way manager
        //classes (since removed) worked don't happen anymore.
        using var env = CreateEnvironment();
        env.MaxDatabases = 2;
        env.Open();

        using (var tx = env.BeginTransaction())
        using (var db = tx.OpenDatabase("custom", new DatabaseConfiguration { Flags = DatabaseOpenFlags.Create }))
        {
            tx.Put(db, "hello", "world");
            tx.Commit();
        }
        using (var tx = env.BeginTransaction(TransactionBeginFlags.ReadOnly))
        {
            using var db = tx.OpenDatabase("custom");
            var result = tx.Get(db, "hello");
            result.ShouldBe("world");
        }
        using (var tx = env.BeginTransaction(TransactionBeginFlags.ReadOnly))
        {
            using var db = tx.OpenDatabase("custom");
            var result = tx.Get(db, "hello");
            result.ShouldBe("world");
        }
    }

    public void database_should_be_dropped()
    {
        using var env = CreateEnvironment();
        env.MaxDatabases = 2;
        env.Open();
        using (var txn = env.BeginTransaction())
        {
            using var db = txn.OpenDatabase("notmaster", new DatabaseConfiguration { Flags = DatabaseOpenFlags.Create });
            txn.Commit();
        }

        using (var txn = env.BeginTransaction())
        {
            using var db = txn.OpenDatabase("notmaster");
            db.Drop(txn);
            txn.Commit();
        }

        using (var txn = env.BeginTransaction())
        {
            var ex = Should.Throw<LightningException>(() => txn.OpenDatabase("notmaster"));
            ex.StatusCode.ShouldBe(-30798);
        }
    }

    public void truncating_the_database()
    {
        using var env = CreateEnvironment();
        env.Open();
        using (var txn = env.BeginTransaction())
        {
            using var db = txn.OpenDatabase();

            txn.Put(db, "hello", "world");
            txn.Commit();
        }

        using (var txn = env.BeginTransaction())
        {
            using var db = txn.OpenDatabase();
            db.Truncate(txn);
            txn.Commit();
        }

        using (var txn = env.BeginTransaction())
        {
            using var db = txn.OpenDatabase();
            var result = txn.Get(db, "hello"u8.ToArray());
            result.resultCode.ShouldBe(MDBResultCode.NotFound);
        }
    }

    public void database_can_get_stats()
    {
        using var env = CreateEnvironment();
        env.Open();
        using var txn = env.BeginTransaction();
        using var db = txn.OpenDatabase();
        
        txn.Put(db, "key", 1.ToString()).ThrowOnError();
        var stats = db.DatabaseStats;
        stats.Entries.ShouldBe(1);
        stats.BranchPages.ShouldBe(0);
        stats.LeafPages.ShouldBe(1);
        stats.OverflowPages.ShouldBe(0);
        stats.PageSize.ShouldBe(env.EnvironmentStats.PageSize);
        stats.BTreeDepth.ShouldBe(1);
    }
    
    public void can_get_database_flags()
    {
        using var env = CreateEnvironment();
        env.MaxDatabases = 10; // Allow more named databases
        env.Open();
        
        // Test with the transaction-based GetFlags method using a named database with IntegerKey flag
        using (var txn = env.BeginTransaction())
        {
            using var db = txn.OpenDatabase("intkey", new DatabaseConfiguration 
            { 
                Flags = DatabaseOpenFlags.Create | DatabaseOpenFlags.IntegerKey 
            });
            
            // Test using explicit transaction
            var flags = db.GetFlags(txn);
            flags.ShouldNotBe(DatabaseOpenFlags.None);
            
            // The flags should include DatabaseOpenFlags.IntegerKey
            flags.HasFlag(DatabaseOpenFlags.IntegerKey).ShouldBeTrue();
            txn.Commit();
        }
        
        // Test default database (should have no special flags)
        using (var txn = env.BeginTransaction())
        {
            using var db = txn.OpenDatabase(new DatabaseConfiguration { Flags = DatabaseOpenFlags.Create });
            
            var flags = db.GetFlags(txn);
            flags.ShouldBe(DatabaseOpenFlags.None);
            txn.Commit();
        }
        
        // Test DuplicatesSort flag
        using (var txn = env.BeginTransaction())
        {
            using var db = txn.OpenDatabase("dupsort", new DatabaseConfiguration 
            { 
                Flags = DatabaseOpenFlags.Create | DatabaseOpenFlags.DuplicatesSort 
            });
            
            var flags = db.GetFlags(txn);
            flags.HasFlag(DatabaseOpenFlags.DuplicatesSort).ShouldBeTrue();
            txn.Commit();
        }
    }

    public void dupsort_delete_subdb_decrements_page_counts()
    {
        // Regression test for LMDB 1.0.3 (ITS#10643): deleting a key whose duplicates
        // spilled to a sub-DB (F_SUBDATA) leaked its branch/leaf page counts in stats.
        using var env = CreateEnvironment(config: new EnvironmentConfiguration { MaxDatabases = 2 });
        env.Open();

        var pageSize = env.EnvironmentStats.PageSize;
        var dupCount = (pageSize * 2) / 32 + 64;
        var key = "dup-subdb-key"u8.ToArray();
        var value = new byte[32];

        using (var tx = env.BeginTransaction())
        using (var db = tx.OpenDatabase("dups", new DatabaseConfiguration
        {
            Flags = DatabaseOpenFlags.Create | DatabaseOpenFlags.DuplicatesSort
        }))
        {
            for (var i = 0; i < dupCount; i++)
            {
                System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(value, i);
                tx.Put(db, key, value).ShouldBe(MDBResultCode.Success);
            }
            tx.Commit().ShouldBe(MDBResultCode.Success);
        }

        using (var tx = env.BeginTransaction(TransactionBeginFlags.ReadOnly))
        using (var db = tx.OpenDatabase("dups"))
        {
            var stats = tx.GetStats(db);
            stats.Entries.ShouldBe(dupCount);
            stats.LeafPages.ShouldBeGreaterThan(1);
        }

        using (var tx = env.BeginTransaction())
        using (var db = tx.OpenDatabase("dups"))
        {
            tx.Delete(db, key).ShouldBe(MDBResultCode.Success);
            tx.Commit().ShouldBe(MDBResultCode.Success);
        }

        using (var tx = env.BeginTransaction(TransactionBeginFlags.ReadOnly))
        using (var db = tx.OpenDatabase("dups"))
        {
            var stats = tx.GetStats(db);
            stats.Entries.ShouldBe(0);
            stats.LeafPages.ShouldBe(0);
            stats.BranchPages.ShouldBe(0);
        }
    }

    public void failed_drop_keeps_database_open_and_valid()
    {
        using var env = CreateEnvironment(config: new EnvironmentConfiguration { MaxDatabases = 2 });
        env.Open();

        using (var tx = env.BeginTransaction())
        using (var db = tx.OpenDatabase("keepme", new DatabaseConfiguration { Flags = DatabaseOpenFlags.Create }))
        {
            tx.Put(db, "k"u8, "v"u8).ShouldBe(MDBResultCode.Success);
            tx.Commit().ShouldBe(MDBResultCode.Success);
        }

        using (var rtx = env.BeginTransaction(TransactionBeginFlags.ReadOnly))
        using (var db = rtx.OpenDatabase("keepme"))
        {
            db.Drop(rtx).ShouldBe(MDBResultCode.ReadOnly);
            db.IsOpened.ShouldBeTrue();
            db.IsReleased.ShouldBeFalse();

            // Database handle remains usable after a failed Drop
            rtx.TryGetSpan(db, "k"u8, out var val).ShouldBeTrue();
            val.SequenceEqual("v"u8).ShouldBeTrue();

            Should.Throw<ArgumentNullException>(() => db.Drop(null!));
            Should.Throw<ArgumentNullException>(() => db.Truncate(null!));
        }
    }

    public void database_stats_throws_safely_after_opening_readonly_transaction_ends()
    {
        using var env = CreateEnvironment();
        env.Open();

        using (var wtx = env.BeginTransaction())
        using (var db = wtx.OpenDatabase())
        {
            wtx.Put(db, "k"u8, "v"u8).ShouldBe(MDBResultCode.Success);
            wtx.Commit().ShouldBe(MDBResultCode.Success);
        }

        LightningDatabase dbFromReadTx;
        using (var rtx = env.BeginTransaction(TransactionBeginFlags.ReadOnly))
        {
            dbFromReadTx = rtx.OpenDatabase();
            dbFromReadTx.DatabaseStats.Entries.ShouldBe(1);
            rtx.Commit().ShouldBe(MDBResultCode.Success);

            // Opening read-only transaction was freed on Commit; accessing DatabaseStats must throw safely
            var ex = Should.Throw<LightningException>(() => _ = dbFromReadTx.DatabaseStats);
            ex.StatusCode.ShouldBe((int)MDBResultCode.BadTxn);
        }
        dbFromReadTx.Dispose();
    }
}
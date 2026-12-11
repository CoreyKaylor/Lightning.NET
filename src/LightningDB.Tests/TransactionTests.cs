using System;
using System.Buffers;
using System.Linq;
using System.Collections.Generic;
using Shouldly;
using System.Runtime.InteropServices;

namespace LightningDB.Tests;

public class TransactionTests : TestBase
{
    public void can_delete_previously_committed_with_multiple_values_by_passing_null_for_value()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, db) =>
        {
            var key = MemoryMarshal.Cast<char, byte>("abcd");

            tx.Put(db, key, MemoryMarshal.Cast<char, byte>("Value1"));
            tx.Put(db, key, MemoryMarshal.Cast<char, byte>("Value2"), PutOptions.AppendData);
            tx.Commit();
            tx.Dispose();

            using var delTxn = env.BeginTransaction();
            var result = delTxn.Delete(db, key, null);
            result.ShouldBe(MDBResultCode.Success);
            result = delTxn.Commit();
            result.ShouldBe(MDBResultCode.Success);
        }, DatabaseOpenFlags.Create | DatabaseOpenFlags.DuplicatesFixed);
    }

    public void transaction_should_be_created()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, _) =>
        {
            tx.State.ShouldBe(LightningTransactionState.Ready);
        });
    }

    public void transaction_should_change_state_on_commit()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, _) =>
        {
            tx.Commit();
            tx.State.ShouldBe(LightningTransactionState.Done);
        });
    }

    public void child_transaction_should_be_created()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, _) =>
        {
            using var subTxn = tx.BeginTransaction();
            subTxn.State.ShouldBe(LightningTransactionState.Ready);
            tx.ShouldBeSameAs(subTxn.ParentTransaction);
        });
    }

    public void reset_transaction_aborted_on_dispose()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, _) =>
        {
            tx.Reset();
            tx.Dispose();
            tx.State.ShouldBe(LightningTransactionState.Released);
        }, transactionFlags: TransactionBeginFlags.ReadOnly);
    }

    public void child_transaction_should_be_aborted_if_parent_is_aborted()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, _) =>
        {
            using var child = tx.BeginTransaction();
            tx.Abort();
            var result = child.Commit();
            result.ShouldBe(MDBResultCode.BadTxn);
        });
    }

    public void try_get_should_verify_finding_and_not_finding_values()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, db) =>
        {
            var key = MemoryMarshal.Cast<char, byte>("key1");
            var value = MemoryMarshal.Cast<char, byte>("value1");

            tx.Put(db, key, value);

            tx.TryGet(db, key.ToArray(), out var retrievedValue).ShouldBeTrue();
            retrievedValue.ShouldBe(value.ToArray());

            var missingKey = MemoryMarshal.Cast<char, byte>("key2");
            tx.TryGet(db, missingKey.ToArray(), out _).ShouldBeFalse();
        });
    }

    public void try_get_with_key_and_value_should_be_found()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, db) =>
        {
            var key = MemoryMarshal.Cast<char, byte>("key3");
            var value = MemoryMarshal.Cast<char, byte>("value3");
            tx.Put(db, key, value);

            var resultBuffer = new byte[value.Length];
            tx.TryGet(db, key.ToArray(), resultBuffer).ShouldBeTrue();
            resultBuffer.ShouldBe(value.ToArray());
        });
    }

    public void try_get_with_span_destination_should_copy_value()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, db) =>
        {
            var key = MemoryMarshal.Cast<char, byte>("spankey");
            var value = MemoryMarshal.Cast<char, byte>("spanvalue");
            tx.Put(db, key, value);

            Span<byte> destination = stackalloc byte[value.Length];
            tx.TryGet(db, key, destination, out var valueLength).ShouldBeTrue();
            valueLength.ShouldBe(value.Length);
            destination.ToArray().ShouldBe(value.ToArray());
        });
    }

    public void try_get_with_too_small_span_should_report_required_length_without_throwing()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, db) =>
        {
            var key = MemoryMarshal.Cast<char, byte>("spankey");
            var value = MemoryMarshal.Cast<char, byte>("spanvalue");
            tx.Put(db, key, value);

            Span<byte> tooSmall = stackalloc byte[1];
            tx.TryGet(db, key, tooSmall, out var valueLength).ShouldBeFalse();
            valueLength.ShouldBe(value.Length);
        });
    }

    public void try_get_with_span_destination_should_report_zero_length_when_not_found()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, db) =>
        {
            var missingKey = MemoryMarshal.Cast<char, byte>("missing");
            Span<byte> destination = stackalloc byte[8];
            tx.TryGet(db, missingKey, destination, out var valueLength).ShouldBeFalse();
            valueLength.ShouldBe(0);
        });
    }

    public void try_get_with_span_destination_should_handle_empty_value()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, db) =>
        {
            var key = MemoryMarshal.Cast<char, byte>("emptykey");
            tx.Put(db, key, ReadOnlySpan<byte>.Empty);

            tx.TryGet(db, key, Span<byte>.Empty, out var valueLength).ShouldBeTrue();
            valueLength.ShouldBe(0);
        });
    }

    public void try_get_with_buffer_writer_should_copy_value()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, db) =>
        {
            var key = MemoryMarshal.Cast<char, byte>("writerkey");
            var value = MemoryMarshal.Cast<char, byte>("writervalue");
            tx.Put(db, key, value);

            var writer = new ArrayBufferWriter<byte>();
            tx.TryGet(db, key, writer).ShouldBeTrue();
            writer.WrittenSpan.ToArray().ShouldBe(value.ToArray());

            var missingKey = MemoryMarshal.Cast<char, byte>("missing");
            tx.TryGet(db, missingKey, writer).ShouldBeFalse();
            writer.WrittenCount.ShouldBe(value.Length);
        });
    }

    public void child_transaction_should_be_aborted_if_parent_is_committed()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, _) =>
        {
            using var child = tx.BeginTransaction();
            tx.Commit();
            var result = child.Commit();
            result.ShouldBe(MDBResultCode.BadTxn);
        });
    }


    public void read_only_transaction_should_change_state_on_reset()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, _) =>
        {
            tx.Reset();
            tx.State.ShouldBe(LightningTransactionState.Reset);
        }, transactionFlags: TransactionBeginFlags.ReadOnly);
    }

    public void read_only_transaction_should_change_state_on_renew()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, _) =>
        {
            tx.Reset();
            tx.Renew();
            tx.State.ShouldBe(LightningTransactionState.Ready);
        }, transactionFlags: TransactionBeginFlags.ReadOnly);
    }

    public void can_count_transaction_entries()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, db) =>
        {
            const int entriesCount = 10;
            for (var i = 0; i < entriesCount; i++)
                tx.Put(db, i.ToString(), i.ToString());

            var count = tx.GetEntriesCount(db);
            count.ShouldBe(entriesCount);
        });
    }

    public void can_get_database_statistics()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((commitTx, db) =>
        {
            commitTx.Commit().ThrowOnError();

            Should.Throw<LightningException>(() => db.DatabaseStats);

            const int entriesCount = 5;
            using var tx = env.BeginTransaction();
            for (var i = 0; i < entriesCount; i++)
                tx.Put(db, i.ToString(), i.ToString()).ThrowOnError();

            var stats = tx.GetStats(db);
            stats.Entries.ShouldBe(entriesCount);
            stats.BranchPages.ShouldBe(0);
            stats.LeafPages.ShouldBe(1);
            stats.OverflowPages.ShouldBe(0);
            stats.PageSize.ShouldBe(env.EnvironmentStats.PageSize);
            stats.BTreeDepth.ShouldBe(1);
        });
    }

    public void transaction_should_support_custom_comparer()
    {
        int Comparison(int l, int r) => l.CompareTo(r);
        var options = new DatabaseConfiguration {Flags = DatabaseOpenFlags.Create};
        int CompareWith(MDBValue l, MDBValue r) => Comparison(l.Read<int>(), r.Read<int>());
        options.CompareWith(Comparer<MDBValue>.Create(new Comparison<MDBValue>((Func<MDBValue, MDBValue, int>)CompareWith)));

        using var env = CreateEnvironment();
        env.Open();
        using (var txnT = env.BeginTransaction())
        using (var db1 = txnT.OpenDatabase(configuration: options, closeOnDispose: true))
        {
            txnT.DropDatabase(db1);
            txnT.Commit();
        }

        using var txn = env.BeginTransaction();
        using var db = txn.OpenDatabase(configuration: options, closeOnDispose: true);

        var keysUnsorted = Enumerable.Range(1, 10000).OrderBy(_ => Guid.NewGuid()).ToList();
        var keysSorted = keysUnsorted.ToArray();
        Array.Sort(keysSorted, new Comparison<int>((Func<int, int, int>)Comparison));

        GC.Collect();
        for (var i = 0; i < keysUnsorted.Count; i++)
            txn.Put(db, BitConverter.GetBytes(keysUnsorted[i]), BitConverter.GetBytes(i));

        using (var c = txn.CreateCursor(db))
        {
            var order = 0;
            (MDBResultCode, MDBValue, MDBValue) result;
            while ((result = c.Next()).Item1 == MDBResultCode.Success)
                result.Item2.Read<int>().ShouldBe(keysSorted[order++]);
        }
    }

    public void transaction_should_support_custom_dup_sorter()
    {
        int Comparison(int l, int r) => -Math.Sign(l - r);

        using var env = CreateEnvironment();
        env.Open();
        using var txn = env.BeginTransaction();
        var options = new DatabaseConfiguration {Flags = DatabaseOpenFlags.Create | DatabaseOpenFlags.DuplicatesFixed};
        int CompareWith(MDBValue l, MDBValue r) => Comparison(l.Read<int>(), r.Read<int>());
        options.FindDuplicatesWith(Comparer<MDBValue>.Create(new Comparison<MDBValue>((Func<MDBValue, MDBValue, int>)CompareWith)));
        using var db = txn.OpenDatabase(configuration: options, closeOnDispose: true);

        var valuesUnsorted = new [] { 2, 10, 5, 0 };
        var valuesSorted = valuesUnsorted.ToArray();
        Array.Sort(valuesSorted, new Comparison<int>((Func<int, int, int>)Comparison));

        using (var c = txn.CreateCursor(db))
            c.Put(BitConverter.GetBytes(123), valuesUnsorted.Select(BitConverter.GetBytes).ToArray());

        using (var c = txn.CreateCursor(db))
        {
            var order = 0;

            (MDBResultCode, MDBValue, MDBValue) result;
            while ((result = c.Next()).Item1 == MDBResultCode.Success)
                result.Item3.Read<int>().ShouldBe(valuesSorted[order++]);
        }
    }
    public void database_should_be_empty_after_truncate()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, db) =>
        {
            // Insert several key-value pairs
            var key1 = MemoryMarshal.Cast<char, byte>("key1");
            var key2 = MemoryMarshal.Cast<char, byte>("key2");
            var value1 = MemoryMarshal.Cast<char, byte>("value1");
            var value2 = MemoryMarshal.Cast<char, byte>("value2");

            tx.Put(db, key1, value1);
            tx.Put(db, key2, value2);

            // Truncate the database
            tx.TruncateDatabase(db);

            // Verify the database is empty
            tx.ContainsKey(db, key1).ShouldBeFalse();
            tx.ContainsKey(db, key2).ShouldBeFalse();
        });
    }

    public void can_get_transaction_id()
    {
        using var env = CreateEnvironment();
        env.Open();

        env.RunTransactionScenario((tx, _) =>
        {
            tx.Id.ShouldBeGreaterThan((nuint)0);
        });
    }

    public void can_compare_key_values()
    {
        using var env = CreateEnvironment();
        env.Open();

        env.RunTransactionScenario((tx, db) =>
        {
            var key1 = MemoryMarshal.Cast<char, byte>("aaa");
            var key2 = MemoryMarshal.Cast<char, byte>("bbb");

            // Key1 should be less than Key2
            tx.CompareKeys(db, key1, key2).ShouldBeLessThan(0);

            // Key2 should be greater than Key1
            tx.CompareKeys(db, key2, key1).ShouldBeGreaterThan(0);

            // Same keys should be equal
            tx.CompareKeys(db, key1, key1).ShouldBe(0);
        });
    }

    public void can_compare_data_values()
    {
        using var env = CreateEnvironment();
        // Set MaxDatabases to allow creating the extra test database
        env.MaxDatabases = 10;
        env.Open();

        env.RunTransactionScenario((tx, db) =>
        {
            // Test with a database that supports duplicates for data comparison
            var dbConfig = new DatabaseConfiguration { Flags = DatabaseOpenFlags.Create | DatabaseOpenFlags.DuplicatesSort };
            using var dupsDb = tx.OpenDatabase("dups_db", dbConfig);

            var data1 = MemoryMarshal.Cast<char, byte>("value1");
            var data2 = MemoryMarshal.Cast<char, byte>("value2");

            // Data1 should be less than Data2
            tx.CompareData(dupsDb, data1, data2).ShouldBeLessThan(0);

            // Data2 should be greater than Data1
            tx.CompareData(dupsDb, data2, data1).ShouldBeGreaterThan(0);

            // Same data values should be equal
            tx.CompareData(dupsDb, data1, data1).ShouldBe(0);
        });
    }

    public void should_use_no_overwrite_option()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, db) =>
        {
            var key = MemoryMarshal.Cast<char, byte>("testKey");
            var value1 = MemoryMarshal.Cast<char, byte>("value1");
            var value2 = MemoryMarshal.Cast<char, byte>("value2");

            // First put succeeds
            var result = tx.Put(db, key, value1);
            result.ShouldBe(MDBResultCode.Success);

            // Second put with NoOverwrite should fail with KeyExist
            result = tx.Put(db, key, value2, PutOptions.NoOverwrite);
            result.ShouldBe(MDBResultCode.KeyExist);

            // Value should remain unchanged
            tx.TryGet(db, key.ToArray(), out var retrievedValue).ShouldBeTrue();
            retrievedValue.ShouldBe(value1.ToArray());
        });
    }

    public void should_use_no_duplicate_data_option()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, db) =>
        {
            var key = MemoryMarshal.Cast<char, byte>("testKey");
            var value1 = MemoryMarshal.Cast<char, byte>("value1");
            var value2 = MemoryMarshal.Cast<char, byte>("value2");

            // Put first value
            var result = tx.Put(db, key, value1);
            result.ShouldBe(MDBResultCode.Success);

            // Put second value
            result = tx.Put(db, key, value2);
            result.ShouldBe(MDBResultCode.Success);

            // Try to put first value again with NoDuplicateData, should fail
            result = tx.Put(db, key, value1, PutOptions.NoDuplicateData);
            result.ShouldBe(MDBResultCode.KeyExist);

            // Different value should succeed
            var value3 = MemoryMarshal.Cast<char, byte>("value3");
            result = tx.Put(db, key, value3, PutOptions.NoDuplicateData);
            result.ShouldBe(MDBResultCode.Success);
        }, DatabaseOpenFlags.Create | DatabaseOpenFlags.DuplicatesSort);
    }

    public void should_use_append_data_option()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, db) =>
        {
            // Create sorted keys
            var keys = Enumerable.Range(1, 5)
                .Select(i => MemoryMarshal.Cast<char, byte>($"key{i:D5}").ToArray())
                .ToArray();

            // Insert keys in order with AppendData option
            foreach (var key in keys)
            {
                var result = tx.Put(db, key, key, PutOptions.AppendData);
                result.ShouldBe(MDBResultCode.Success);
            }

            // Verify all keys were inserted correctly
            for (int i = 0; i < keys.Length; i++)
            {
                tx.TryGet(db, keys[i].ToArray(), out var value).ShouldBeTrue();
                value.ShouldBe(keys[i].ToArray());
            }

            // Inserting in wrong order should fail with KeyExist,
            var outOfOrderKey = MemoryMarshal.Cast<char, byte>("key00000");
            var putResult = tx.Put(db, outOfOrderKey, outOfOrderKey, PutOptions.AppendData);
            putResult.ShouldBe(MDBResultCode.KeyExist);
            var entriesCount = tx.GetEntriesCount(db);
            entriesCount.ShouldBeGreaterThanOrEqualTo(keys.Length);
        });
    }

    public void should_use_append_duplicate_data_option()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, db) =>
        {
            var key = MemoryMarshal.Cast<char, byte>("testKey");

            // Create sorted values
            var values = Enumerable.Range(1, 5)
                .Select(i => MemoryMarshal.Cast<char, byte>($"value{i:D5}").ToArray())
                .ToArray();

            // Insert first value normally
            var result = tx.Put(db, key, values[0]);
            result.ShouldBe(MDBResultCode.Success);

            // Insert remaining values in order with AppendDuplicateData option
            for (int i = 1; i < values.Length; i++)
            {
                result = tx.Put(db, key, values[i], PutOptions.AppendDuplicateData);
                result.ShouldBe(MDBResultCode.Success);
            }

            // Check that all values are associated with the key
            using var cursor = tx.CreateCursor(db);
            cursor.Set(key.ToArray());
            var count = 0;
            do
            {
                var (resultCode, retrievedKey, retrievedValue) = cursor.GetCurrent();
                resultCode.ShouldBe(MDBResultCode.Success);
                count++;
            } while (cursor.NextDuplicate().resultCode == MDBResultCode.Success);

            count.ShouldBe(values.Length);
        }, DatabaseOpenFlags.Create | DatabaseOpenFlags.DuplicatesSort);
    }

    public void should_handle_combined_put_options()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, db) =>
        {
            var key = MemoryMarshal.Cast<char, byte>("testKey");
            var value1 = MemoryMarshal.Cast<char, byte>("value1");
            var value2 = MemoryMarshal.Cast<char, byte>("value2");

            // First put succeeds
            var result = tx.Put(db, key, value1);
            result.ShouldBe(MDBResultCode.Success);

            // Combined options: NoOverwrite | AppendData
            // Since NoOverwrite will prevent overwriting the key,
            // AppendData won't matter in this case
            result = tx.Put(db, key, value2, PutOptions.NoOverwrite | PutOptions.AppendData);
            result.ShouldBe(MDBResultCode.KeyExist);

            // Value should remain unchanged
            tx.TryGet(db, key.ToArray(), out var retrievedValue).ShouldBeTrue();
            retrievedValue.ShouldBe(value1.ToArray());
        });
    }

    public void should_handle_reserve_space_option()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, db) =>
        {
            var key = MemoryMarshal.Cast<char, byte>("reserveKey");

            // Create a value with a specific size
            var valueSize = 128;
            var value = new byte[valueSize];
            for (int i = 0; i < valueSize; i++)
            {
                value[i] = (byte)(i % 256);
            }

            // In a real implementation with ReserveSpace, you'd get a pointer
            // to fill directly, but for testing we can just verify it works
            var result = tx.Put(db, key, value, PutOptions.ReserveSpace);

            // This option is mostly used for direct memory manipulation
            // which is difficult to test in a managed environment
            // We can at least verify the key exists
            tx.ContainsKey(db, key).ShouldBeTrue();
        });
    }

    public void can_prepare_and_commit_transaction()
    {
        using var env = CreateEnvironment();
        env.Open();

        using (var tx = env.BeginTransaction())
        using (var db = tx.OpenDatabase())
        {
            tx.Put(db, "prepared"u8.ToArray(), "committed"u8.ToArray());
            tx.Prepare().ShouldBe(MDBResultCode.Success);
            tx.State.ShouldBe(LightningTransactionState.Prepared);
            tx.Commit().ShouldBe(MDBResultCode.Success);
        }

        using (var tx = env.BeginTransaction(TransactionBeginFlags.ReadOnly))
        using (var db = tx.OpenDatabase())
        {
            var (resultCode, _, value) = tx.Get(db, "prepared"u8.ToArray());
            resultCode.ShouldBe(MDBResultCode.Success);
            value.CopyToNewArray().ShouldBe("committed"u8.ToArray());
        }
    }

    public void can_prepare_and_abort_transaction()
    {
        using var env = CreateEnvironment();
        env.Open();

        using (var tx = env.BeginTransaction())
        using (var db = tx.OpenDatabase())
        {
            tx.Put(db, "prepared"u8.ToArray(), "aborted"u8.ToArray());
            tx.Prepare().ShouldBe(MDBResultCode.Success);
            tx.Abort();
        }

        using (var tx = env.BeginTransaction(TransactionBeginFlags.ReadOnly))
        using (var db = tx.OpenDatabase())
        {
            var (resultCode, _, _) = tx.Get(db, "prepared"u8.ToArray());
            resultCode.ShouldBe(MDBResultCode.NotFound);
        }
    }

    public void prepare_on_readonly_transaction_throws()
    {
        using var env = CreateEnvironment();
        env.Open();
        using var tx = env.BeginTransaction(TransactionBeginFlags.ReadOnly);
        Should.Throw<InvalidOperationException>(() => tx.Prepare());
    }

    public void prepare_twice_throws()
    {
        using var env = CreateEnvironment();
        env.Open();
        using var tx = env.BeginTransaction();
        using var db = tx.OpenDatabase();
        tx.Put(db, "key"u8.ToArray(), "value"u8.ToArray());
        tx.Prepare().ShouldBe(MDBResultCode.Success);
        Should.Throw<InvalidOperationException>(() => tx.Prepare());
        tx.Abort();
    }

    public void prepare_on_child_transaction_throws()
    {
        using var env = CreateEnvironment();
        env.Open();
        using var parent = env.BeginTransaction();
        using var child = parent.BeginTransaction();
        Should.Throw<InvalidOperationException>(() => child.Prepare());
        Should.Throw<InvalidOperationException>(() => child.Commit(TransactionCommitFlags.Prepare));
    }

    public void prepare_failure_marks_transaction_done_and_releases_write_lock()
    {
        using var env = CreateEnvironment(config: new EnvironmentConfiguration { MapSize = 128 * 1024 });
        env.Open();

        var payload = new byte[4096];
        using (var tx = env.BeginTransaction())
        using (var db = tx.OpenDatabase())
        {
            MDBResultCode putResult = MDBResultCode.Success;
            for (var i = 0; i < 200 && putResult == MDBResultCode.Success; i++)
            {
                putResult = tx.Put(db, BitConverter.GetBytes(i), payload);
            }
            putResult.ShouldBe(MDBResultCode.MapFull);

            tx.Prepare().ShouldBe(MDBResultCode.BadTxn);
            tx.State.ShouldBe(LightningTransactionState.Done);
        }

        // Write lock must have been released without double-freeing on Dispose
        using (var nextTx = env.BeginTransaction())
        using (var db = nextTx.OpenDatabase())
        {
            nextTx.Put(db, "after"u8, "ok"u8).ShouldBe(MDBResultCode.Success);
            nextTx.Commit().ShouldBe(MDBResultCode.Success);
        }
    }

    public void commit_with_keep_preserves_transaction_on_failure_until_aborted()
    {
        using var env = CreateEnvironment(config: new EnvironmentConfiguration { MapSize = 128 * 1024 });
        env.Open();

        var payload = new byte[4096];
        using (var tx = env.BeginTransaction())
        using (var db = tx.OpenDatabase())
        {
            var cursor = tx.CreateCursor(db);
            var valueCursor = tx.CreateValueCursor(db);

            MDBResultCode putResult = MDBResultCode.Success;
            for (var i = 0; i < 200 && putResult == MDBResultCode.Success; i++)
            {
                putResult = tx.Put(db, BitConverter.GetBytes(i), payload);
            }
            putResult.ShouldBe(MDBResultCode.MapFull);

            tx.Commit(TransactionCommitFlags.Keep).ShouldBe(MDBResultCode.BadTxn);
            tx.State.ShouldBe(LightningTransactionState.Ready);

            Should.NotThrow(() => cursor.Dispose());
            valueCursor.Dispose();

            tx.Abort();
            tx.State.ShouldBe(LightningTransactionState.Done);
        }

        using (var nextTx = env.BeginTransaction())
        using (var db = nextTx.OpenDatabase())
        {
            nextTx.Put(db, "after"u8, "ok"u8).ShouldBe(MDBResultCode.Success);
            nextTx.Commit().ShouldBe(MDBResultCode.Success);
        }
    }

    public void commit_with_prepare_and_keep_flags()
    {
        using var env = CreateEnvironment(config: new EnvironmentConfiguration { MapSize = 128 * 1024 });
        env.Open();

        // Happy path: prepare via Commit(Prepare), then commit via Commit(Keep)
        using (var tx = env.BeginTransaction())
        using (var db = tx.OpenDatabase())
        {
            tx.Put(db, "k"u8, "v"u8).ShouldBe(MDBResultCode.Success);
            tx.Commit(TransactionCommitFlags.Prepare).ShouldBe(MDBResultCode.Success);
            tx.State.ShouldBe(LightningTransactionState.Prepared);
            tx.Commit(TransactionCommitFlags.Keep).ShouldBe(MDBResultCode.Success);
            tx.State.ShouldBe(LightningTransactionState.Done);
        }

        using (var rtx = env.BeginTransaction(TransactionBeginFlags.ReadOnly))
        using (var db = rtx.OpenDatabase())
        {
            rtx.TryGetSpan(db, "k"u8, out var val).ShouldBeTrue();
            val.SequenceEqual("v"u8).ShouldBeTrue();
        }

        // Failure path: Prepare | Keep keeps the transaction alive for Dispose to abort
        var payload = new byte[4096];
        using (var tx = env.BeginTransaction())
        using (var db = tx.OpenDatabase())
        {
            MDBResultCode putResult = MDBResultCode.Success;
            for (var i = 0; i < 200 && putResult == MDBResultCode.Success; i++)
            {
                putResult = tx.Put(db, BitConverter.GetBytes(i), payload);
            }
            putResult.ShouldBe(MDBResultCode.MapFull);

            tx.Commit(TransactionCommitFlags.Prepare | TransactionCommitFlags.Keep).ShouldBe(MDBResultCode.BadTxn);
            tx.State.ShouldBe(LightningTransactionState.Ready);
        }

        using (var nextTx = env.BeginTransaction())
        using (var db = nextTx.OpenDatabase())
        {
            nextTx.Put(db, "after"u8, "ok"u8).ShouldBe(MDBResultCode.Success);
            nextTx.Commit().ShouldBe(MDBResultCode.Success);
        }
    }

    public void can_rollback_last_committed_transaction()
    {
        var path = TempPath();
        using (var env = CreateEnvironment(path))
        {
            env.Open();

            using (var tx = env.BeginTransaction())
            using (var db = tx.OpenDatabase())
            {
                tx.Put(db, "first"u8.ToArray(), "kept"u8.ToArray());
                tx.Commit().ThrowOnError();
            }

            ulong lastId;
            using (var tx = env.BeginTransaction())
            using (var db = tx.OpenDatabase())
            {
                tx.Put(db, "second"u8.ToArray(), "rolled back"u8.ToArray());
                lastId = tx.Id;
                tx.Commit().ThrowOnError();
            }

            env.RollbackLastTransaction(lastId).ShouldBe(MDBResultCode.Success);
            env.RollbackLastTransaction(lastId).ShouldBe(MDBResultCode.CantRollback);

            //the rollback takes effect immediately in the running environment
            using (var tx = env.BeginTransaction(TransactionBeginFlags.ReadOnly))
            using (var db = tx.OpenDatabase())
            {
                tx.ContainsKey(db, "first"u8.ToArray()).ShouldBeTrue();
                tx.ContainsKey(db, "second"u8.ToArray()).ShouldBeFalse();
            }

            //a write commit is required after a rollback before the environment
            //can be closed and reopened (see RollbackLastTransaction remarks)
            using (var tx = env.BeginTransaction())
            using (var db = tx.OpenDatabase())
            {
                tx.Put(db, "third"u8.ToArray(), "after rollback"u8.ToArray());
                tx.Commit().ThrowOnError();
            }
        }

        using (var env = CreateEnvironment(path))
        {
            env.Open();
            using var tx = env.BeginTransaction(TransactionBeginFlags.ReadOnly);
            using var db = tx.OpenDatabase();
            tx.ContainsKey(db, "first"u8.ToArray()).ShouldBeTrue();
            tx.ContainsKey(db, "second"u8.ToArray()).ShouldBeFalse();
            tx.ContainsKey(db, "third"u8.ToArray()).ShouldBeTrue();
        }
    }

    public void delete_by_key_with_null_database_throws_argument_null()
    {
        using var env = CreateEnvironment();
        env.Open();
        using var tx = env.BeginTransaction();
        Should.Throw<ArgumentNullException>(() => tx.Delete(null!, "key"u8));
    }

    public void mdbvalue_copy_to_short_destination_throws_instead_of_overrunning()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, db) =>
        {
            tx.Put(db, "key"u8, "a value longer than one byte"u8).ThrowOnError();
            var (resultCode, _, value) = tx.Get(db, "key"u8);
            resultCode.ShouldBe(MDBResultCode.Success);

            Should.Throw<ArgumentException>(() => value.CopyTo(new byte[1]));

            var exact = new byte[value.AsSpan().Length];
            value.CopyTo(exact);
            exact.ShouldBe("a value longer than one byte"u8.ToArray());
        });
    }

    public void combined_readonly_transaction_flags_still_mark_transaction_readonly()
    {
        using var env = CreateEnvironment();
        env.Open();

        using var tx = env.BeginTransaction(TransactionBeginFlags.ReadOnly | TransactionBeginFlags.NoSync);
        tx.IsReadOnly.ShouldBeTrue();
        tx.Reset();
        tx.Renew().ShouldBe(MDBResultCode.Success);
    }

    public void mdbvalue_read_bounds_checks_buffer_and_exposes_length()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, db) =>
        {
            var (notFoundCode, _, missing) = tx.Get(db, "missing"u8);
            notFoundCode.ShouldBe(MDBResultCode.NotFound);
            missing.IsEmpty.ShouldBeTrue();
            missing.Length.ShouldBe(0);
            Should.Throw<ArgumentOutOfRangeException>(() => missing.Read<int>());

            tx.Put(db, "short"u8, [1, 2]).ThrowOnError();
            var (shortCode, _, shortVal) = tx.Get(db, "short"u8);
            shortCode.ShouldBe(MDBResultCode.Success);
            shortVal.IsEmpty.ShouldBeFalse();
            shortVal.Length.ShouldBe(2);
            Should.Throw<ArgumentOutOfRangeException>(() => shortVal.Read<int>());
            shortVal.Read<short>().ShouldBe(BitConverter.ToInt16([1, 2]));
        });
    }

    public void get_and_try_get_out_readonly_span_work_with_scoped_keys()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, db) =>
        {
            tx.Put(db, "hello"u8, "world"u8).ThrowOnError();

            ReadOnlySpan<byte> value;
            {
                Span<byte> stackKey = stackalloc byte[5];
                "hello"u8.CopyTo(stackKey);
                tx.Get(db, stackKey, out value).ShouldBe(MDBResultCode.Success);
            }
            value.SequenceEqual("world"u8).ShouldBeTrue();

            tx.TryGetSpan(db, "hello"u8, out var tryVal).ShouldBeTrue();
            tryVal.SequenceEqual("world"u8).ShouldBeTrue();

            tx.TryGetSpan(db, "missing"u8, out var missingVal).ShouldBeFalse();
            missingVal.IsEmpty.ShouldBeTrue();
        });
    }

    public void try_get_and_contains_key_throw_on_non_notfound_errors()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunTransactionScenario((tx, db) =>
        {
            // Empty key returns MDB_BAD_VALSIZE (not NotFound) and must surface as LightningException
            Should.Throw<LightningException>(() => tx.TryGetSpan(db, ReadOnlySpan<byte>.Empty, out _))
                .StatusCode.ShouldBe((int)MDBResultCode.BadValSize);
            Should.Throw<LightningException>(() => tx.TryGet(db, ReadOnlySpan<byte>.Empty, out var _))
                .StatusCode.ShouldBe((int)MDBResultCode.BadValSize);
            Should.Throw<LightningException>(() => tx.TryGet(db, ReadOnlySpan<byte>.Empty, new byte[8]))
                .StatusCode.ShouldBe((int)MDBResultCode.BadValSize);
            Should.Throw<LightningException>(() => tx.TryGet(db, ReadOnlySpan<byte>.Empty, new byte[8].AsSpan(), out _))
                .StatusCode.ShouldBe((int)MDBResultCode.BadValSize);
            Should.Throw<LightningException>(() => tx.TryGet(db, ReadOnlySpan<byte>.Empty, new System.Buffers.ArrayBufferWriter<byte>()))
                .StatusCode.ShouldBe((int)MDBResultCode.BadValSize);
            Should.Throw<LightningException>(() => tx.ContainsKey(db, ReadOnlySpan<byte>.Empty))
                .StatusCode.ShouldBe((int)MDBResultCode.BadValSize);
        });
    }

    public void transaction_reserve_writes_inline_and_overflow_values_zero_copy()
    {
        using var env = CreateEnvironment(config: new EnvironmentConfiguration { PageSize = 4096 });
        env.Open();

        using (var tx = env.BeginTransaction())
        using (var db = tx.OpenDatabase())
        {
            // Inline value with scoped stackalloc key
            Span<byte> reserved;
            {
                Span<byte> stackKey = stackalloc byte[4];
                "k001"u8.CopyTo(stackKey);
                tx.Reserve(db, stackKey, 12, out reserved, PutOptions.AppendData).ShouldBe(MDBResultCode.Success);
            }
            reserved.Length.ShouldBe(12);
            "hello world!"u8.CopyTo(reserved);

            // Large overflow-page value (12KB > 4KB page)
            var largePayload = new byte[12 * 1024];
            for (var i = 0; i < largePayload.Length; i++)
                largePayload[i] = (byte)(i * 31);
            tx.Reserve(db, "k002"u8, largePayload.Length, out var largeReserved, PutOptions.AppendData)
                .ShouldBe(MDBResultCode.Success);
            largeReserved.Length.ShouldBe(largePayload.Length);
            largePayload.CopyTo(largeReserved);

            // Zero-length reserve
            tx.Reserve(db, "k003"u8, 0, out var emptyReserved, PutOptions.AppendData).ShouldBe(MDBResultCode.Success);
            emptyReserved.Length.ShouldBe(0);

            // NoOverwrite collision returns KeyExist and empty reserved span (never writable existing data)
            tx.Reserve(db, "k001"u8, 12, out var existingReserved, PutOptions.NoOverwrite)
                .ShouldBe(MDBResultCode.KeyExist);
            existingReserved.IsEmpty.ShouldBeTrue();

            // Negative size throws
            Should.Throw<ArgumentOutOfRangeException>(() => tx.Reserve(db, "k004"u8, -1, out _));

            tx.Commit().ShouldBe(MDBResultCode.Success);
        }

        // Verify persisted data in a fresh read transaction
        using (var rtx = env.BeginTransaction(TransactionBeginFlags.ReadOnly))
        using (var db = rtx.OpenDatabase())
        {
            rtx.TryGetSpan(db, "k001"u8, out var v1).ShouldBeTrue();
            v1.SequenceEqual("hello world!"u8).ShouldBeTrue();

            rtx.TryGetSpan(db, "k002"u8, out var v2).ShouldBeTrue();
            v2.Length.ShouldBe(12 * 1024);
            for (var i = 0; i < v2.Length; i++)
                v2[i].ShouldBe((byte)(i * 31));

            rtx.TryGetSpan(db, "k003"u8, out var v3).ShouldBeTrue();
            v3.Length.ShouldBe(0);
        }
    }

    public void distinct_disposed_transactions_preserve_equality_and_hashcode_contract()
    {
        using var env = CreateEnvironment();
        env.Open(EnvironmentOpenFlags.NoThreadLocalStorage);

        var tx1 = env.BeginTransaction(TransactionBeginFlags.ReadOnly);
        var tx2 = env.BeginTransaction(TransactionBeginFlags.ReadOnly);
        tx1.Equals(tx2).ShouldBeFalse();

        tx1.Dispose();
        tx2.Dispose();

        // Two distinct transactions must not suddenly compare equal after both are disposed
        tx1.Equals(tx2).ShouldBeFalse();
        tx1.Equals(tx1).ShouldBeTrue();
    }

    public void reset_transaction_cannot_be_reset_after_done_or_on_child_and_can_be_aborted()
    {
        using var env = CreateEnvironment();
        env.Open();

        // Committed read-only transaction must not allow Reset (would UAF freed MDB_txn)
        using (var tx = env.BeginTransaction(TransactionBeginFlags.ReadOnly))
        {
            tx.Commit().ShouldBe(MDBResultCode.Success);
            Should.Throw<InvalidOperationException>(() => tx.Reset());
        }

        // Aborted read-only transaction must not allow Reset
        using (var tx = env.BeginTransaction(TransactionBeginFlags.ReadOnly))
        {
            tx.Abort();
            Should.Throw<InvalidOperationException>(() => tx.Reset());
        }

        // Reset read-only transaction can be aborted explicitly and disposed cleanly
        using (var tx = env.BeginTransaction(TransactionBeginFlags.ReadOnly))
        {
            tx.Reset();
            tx.State.ShouldBe(LightningTransactionState.Reset);
            tx.Abort();
            tx.State.ShouldBe(LightningTransactionState.Done);
        }

        // Nested read-only transaction under a write transaction cannot be reset
        using (var parent = env.BeginTransaction())
        using (var child = parent.BeginTransaction(TransactionBeginFlags.ReadOnly))
        {
            Should.Throw<InvalidOperationException>(() => child.Reset());
        }
    }

    public void failed_renew_keeps_transaction_in_reset_state_for_retry_and_dispose()
    {
        using var env = CreateEnvironment();
        env.Open();

        using var tx1 = env.BeginTransaction(TransactionBeginFlags.ReadOnly);
        tx1.Reset();

        using (var tx2 = env.BeginTransaction(TransactionBeginFlags.ReadOnly))
        {
            var ex = Should.Throw<LightningException>(() => tx1.Renew());
            ex.StatusCode.ShouldBe((int)MDBResultCode.BadRSlot);
            tx1.State.ShouldBe(LightningTransactionState.Reset);
        }

        // After the active reader transaction on this thread ends, tx1 can still be renewed cleanly
        tx1.Renew().ShouldBe(MDBResultCode.Success);
        tx1.State.ShouldBe(LightningTransactionState.Ready);
    }

    public void disposing_reset_transaction_frees_native_handle_and_notls_reader_slot()
    {
        using var env = CreateEnvironment(config: new EnvironmentConfiguration { MaxReaders = 1 });
        env.Open(EnvironmentOpenFlags.NoThreadLocalStorage);

        var tx1 = env.BeginTransaction(TransactionBeginFlags.ReadOnly);
        tx1.Reset();
        tx1.Dispose();
        tx1.State.ShouldBe(LightningTransactionState.Released);

        // In MDB_NOTLS mode, mdb_txn_reset retains the reader slot until mdb_txn_abort frees the txn.
        // If Dispose skipped mdb_txn_abort, this second BeginTransaction would throw MDB_READERS_FULL.
        using var tx2 = env.BeginTransaction(TransactionBeginFlags.ReadOnly);
        tx2.State.ShouldBe(LightningTransactionState.Ready);
    }

    public void span_apis_accept_stackalloc_buffers_without_ref_safety_errors()
    {
        using var env = CreateEnvironment(config: new EnvironmentConfiguration { MaxDatabases = 2 });
        env.Open();

        Span<byte> keyBuf = stackalloc byte[4];
        Span<byte> valBuf = stackalloc byte[4];
        Span<byte> destBuf = stackalloc byte[8];
        Span<int> multiVals = stackalloc int[] { 10, 20, 30 };

        "key1"u8.CopyTo(keyBuf);
        "val1"u8.CopyTo(valBuf);

        using var tx = env.BeginTransaction();
        using var db = tx.OpenDatabase("dup", new DatabaseConfiguration
        {
            Flags = DatabaseOpenFlags.Create | DatabaseOpenFlags.DuplicatesSort | DatabaseOpenFlags.DuplicatesFixed
        });

        tx.Put(db, keyBuf, valBuf).ShouldBe(MDBResultCode.Success);
        tx.ContainsKey(db, keyBuf).ShouldBeTrue();
        tx.CompareKeys(db, keyBuf, keyBuf).ShouldBe(0);

        // Previously failed to compile with CS8350 when keyBuf/destBuf were stackalloc spans
        tx.TryGet(db, keyBuf, destBuf, out var length).ShouldBeTrue();
        length.ShouldBe(4);
        destBuf[..length].SequenceEqual("val1"u8).ShouldBeTrue();

        tx.Delete(db, keyBuf, valBuf).ShouldBe(MDBResultCode.Success);

        using var cursor = tx.CreateCursor(db);
        cursor.PutMultiple<int>(keyBuf, multiVals).ShouldBe(MDBResultCode.Success);

        // Previously failed to compile with CS8350 because AllFixedValuePagesFor returns a ref struct
        var sum = 0;
        foreach (var page in cursor.AllFixedValuePagesFor<int>(keyBuf))
        {
            foreach (var item in page)
                sum += item;
        }
        sum.ShouldBe(60);
    }
}

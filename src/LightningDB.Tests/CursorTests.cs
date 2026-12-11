using System;
using System.Linq;
using Shouldly;
using static System.Text.Encoding;

namespace LightningDB.Tests;

public class CursorTests : TestBase
{
    private static byte[][] PopulateCursorValues(LightningCursor cursor, int count = 5, string keyPrefix = "key")
    {
        var keys = Enumerable.Range(1, count)
            .Select(i => UTF8.GetBytes(keyPrefix + i))
            .ToArray();

        foreach (var k in keys)
        {
            var result = cursor.Put(k, k, CursorPutOptions.None);
            result.ShouldBe(MDBResultCode.Success);
        }

        return keys;
    }

    private static byte[][] PopulateMultipleCursorValues(LightningCursor cursor, string key = "TestKey")
    {
        var values = Enumerable.Range(1, 5).Select(BitConverter.GetBytes).ToArray();
        var result = cursor.Put(UTF8.GetBytes(key), values);
        result.ShouldBe(MDBResultCode.Success);
        var notDuplicate = values[0];
        result = cursor.Put(notDuplicate, notDuplicate, CursorPutOptions.NoDuplicateData);
        result.ShouldBe(MDBResultCode.Success);
        return values;
    }

    public void cursor_should_be_created()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) => c.ShouldNotBeNull());
    }

    public void cursor_should_put_values()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((tx, _, c) =>
        {
            PopulateCursorValues(c);
            var result = tx.Commit();
            result.ShouldBe(MDBResultCode.Success);
        });
    }

    public void cursor_should_set_span_key()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var keys = PopulateCursorValues(c);
            var firstKey = keys.First();
            var result = c.Set(firstKey.AsSpan());
            result.ShouldBe(MDBResultCode.Success);
            var current = c.GetCurrent();
            firstKey.ShouldBe(current.key.CopyToNewArray());
        });
    }

    public void cursor_should_move_to_last()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var keys = PopulateCursorValues(c);
            var lastKey = keys.Last();
            var result = c.Last();
            result.resultCode.ShouldBe(MDBResultCode.Success);
            lastKey.ShouldBe(result.key.CopyToNewArray());
        });
    }

    public void cursor_should_move_to_first()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var keys = PopulateCursorValues(c);
            var firstKey = keys.First();
            var result = c.First();
            result.resultCode.ShouldBe(MDBResultCode.Success);
            firstKey.ShouldBe(result.key.CopyToNewArray());
        });
    }

    public void should_iterate_through_cursor()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((tx, db, c) =>
        {
            var keys = PopulateCursorValues(c);
            using var c2 = tx.CreateCursor(db);
            var items = c2.AsEnumerable().Select((x, i) => (x, i)).ToList();
            foreach (var (x, i) in items)
            {
                keys[i].ShouldBe(x.Item1.CopyToNewArray());
            }

            keys.Length.ShouldBe(items.Count);
        });
    }

    public void should_iterate_through_cursor_with_foreach()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((tx, db, c) =>
        {
            var keys = PopulateCursorValues(c);
            using var c2 = tx.CreateCursor(db);
            var i = 0;
            foreach (var (key, value) in c2.AsEnumerable())
            {
                keys[i].ShouldBe(key.CopyToNewArray());
                keys[i].ShouldBe(value.CopyToNewArray());
                i++;
            }

            keys.Length.ShouldBe(i);
        });
    }

    public void should_iterate_through_duplicate_values_with_foreach()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var key = "TestKey"u8.ToArray();
            var values = Enumerable.Range(1, 5).Select(i => UTF8.GetBytes($"value{i}")).ToArray();
            foreach (var value in values)
            {
                c.Put(key, value, CursorPutOptions.None);
            }

            var i = 0;
            foreach (var value in c.AllValuesFor(key))
            {
                values[i].ShouldBe(value.CopyToNewArray());
                i++;
            }

            values.Length.ShouldBe(i);
        }, DatabaseOpenFlags.DuplicatesSort | DatabaseOpenFlags.Create);
    }

    public void cursor_should_delete_elements()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((tx, db, c) =>
        {
            var keys = PopulateCursorValues(c).Take(2).ToArray();
            for (var i = 0; i < 2; ++i)
            {
                c.Next();
                c.Delete();
            }

            using var c2 = tx.CreateCursor(db);
            c2.AsEnumerable().ShouldNotContain(x => keys.Any(k => x.Item1.CopyToNewArray() == k));
        });
    }

    public void should_put_multiple()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) => { PopulateMultipleCursorValues(c); },
            DatabaseOpenFlags.DuplicatesFixed | DatabaseOpenFlags.Create);
    }

    public void should_get_multiple()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var key = "TestKey"u8.ToArray();
            var keys = PopulateMultipleCursorValues(c);
            c.Set(key);
            c.NextDuplicate();
            var (resultCode, _, value) = c.GetMultiple();
            resultCode.ShouldBe(MDBResultCode.Success);
            value.CopyToNewArray().Split(sizeof(int)).ToArray().ShouldBe(keys);
        }, DatabaseOpenFlags.DuplicatesFixed | DatabaseOpenFlags.Create);
    }

    public void should_get_next_multiple()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var key = "TestKey"u8.ToArray();
            var keys = PopulateMultipleCursorValues(c);
            c.Set(key);
            var (resultCode, _, value) = c.NextMultiple();
            resultCode.ShouldBe(MDBResultCode.Success);
            value.CopyToNewArray().Split(sizeof(int)).ToArray().ShouldBe(keys);
        }, DatabaseOpenFlags.DuplicatesFixed | DatabaseOpenFlags.Create);
    }

    public void should_advance_key_to_closest_when_key_not_found()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var expected = PopulateCursorValues(c).First();
            var result = c.Set("key"u8.ToArray());
            result.ShouldBe(MDBResultCode.NotFound);
            var (_, key, _) = c.GetCurrent();
            key.CopyToNewArray().ShouldBe(expected);
        });
    }

    public void should_set_key_and_get()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var expected = PopulateCursorValues(c).ElementAt(2);
            var result = c.SetKey(expected);
            result.resultCode.ShouldBe(MDBResultCode.Success);
            result.key.CopyToNewArray().ShouldBe(expected);
        }); 
    }
        
    public void should_set_key_and_get_with_span()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var expected = PopulateCursorValues(c).ElementAt(2);
            var result = c.SetKey(expected.AsSpan());
            result.resultCode.ShouldBe(MDBResultCode.Success);
            result.key.CopyToNewArray().ShouldBe(expected);
        }); 
    }
        
    public void should_get_both()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var expected = PopulateCursorValues(c).ElementAt(2);
            var result = c.GetBoth(expected, expected);
            result.ShouldBe(MDBResultCode.Success);
        }, DatabaseOpenFlags.DuplicatesFixed | DatabaseOpenFlags.Create); 
    }
        
    public void should_get_both_with_span()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var expected = PopulateCursorValues(c).ElementAt(2);
            var expectedSpan = expected.AsSpan();
            var result = c.GetBoth(expectedSpan, expectedSpan);
            result.ShouldBe(MDBResultCode.Success);
        }, DatabaseOpenFlags.DuplicatesFixed | DatabaseOpenFlags.Create); 
    }
        
    public void should_move_to_previous()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var expected = PopulateCursorValues(c).ElementAt(2);
            var expectedSpan = expected.AsSpan();
            c.GetBoth(expectedSpan, expectedSpan);
            var result = c.Previous();
            result.resultCode.ShouldBe(MDBResultCode.Success);
        }); 
    }
        
    public void should_set_range_with_span()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var values = PopulateCursorValues(c);
            var firstAfter = values[0].AsSpan();
            var result = c.SetRange(firstAfter);
            result.ShouldBe(MDBResultCode.Success);
            var current = c.GetCurrent();
            current.value.CopyToNewArray().ShouldBe(values[0]);
        }); 
    }
        
    public void should_get_both_range()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var key = "TestKey"u8.ToArray();
            var values = PopulateMultipleCursorValues(c);
            var result = c.GetBothRange(key, values[1]);
            result.ShouldBe(MDBResultCode.Success);
            var current = c.GetCurrent();
            current.value.Read<int>().ShouldBe(2);
        }, DatabaseOpenFlags.DuplicatesFixed | DatabaseOpenFlags.Create);
    }

    public void should_get_both_range_with_span()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var key = "TestKey"u8.ToArray().AsSpan();
            var values = PopulateMultipleCursorValues(c);
            var result = c.GetBothRange(key, values[1].AsSpan());
            result.ShouldBe(MDBResultCode.Success);
            var current = c.GetCurrent();
            current.value.Read<int>().ShouldBe(2);
        }, DatabaseOpenFlags.DuplicatesFixed | DatabaseOpenFlags.Create);
    }

    public void should_move_to_first_duplicate()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var key = "TestKey"u8.ToArray();
            var values = PopulateMultipleCursorValues(c);
            var result = c.GetBothRange(key, values[1]);
            result.ShouldBe(MDBResultCode.Success);
            var dupResult = c.FirstDuplicate();
            dupResult.resultCode.ShouldBe(MDBResultCode.Success);
            dupResult.value.Read<int>().ShouldBe(1);
        }, DatabaseOpenFlags.DuplicatesFixed | DatabaseOpenFlags.Create);
    }

    public void should_move_to_last_duplicate()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var key = "TestKey"u8.ToArray();
            var values = PopulateMultipleCursorValues(c);
            c.Set(key);
            var result = c.LastDuplicate();
            result.resultCode.ShouldBe(MDBResultCode.Success);
            result.value.Read<int>().ShouldBe(5);
        }, DatabaseOpenFlags.DuplicatesFixed | DatabaseOpenFlags.Create);
    }
    
    public void all_values_for_should_only_return_matching_key_values()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var key1 = "TestKey1"u8.ToArray();
            var key2 = "TestKey2"u8.ToArray();
    
            var key1Values = Enumerable.Range(1, 5).Select(i => UTF8.GetBytes($"key1_value{i}")).ToArray();
            var key2Values = Enumerable.Range(1, 3).Select(i => UTF8.GetBytes($"key2_value{i}")).ToArray();
    
            foreach (var value in key1Values)
            {
                c.Put(key1, value, CursorPutOptions.None);
            }
    
            foreach (var value in key2Values)
            {
                c.Put(key2, value, CursorPutOptions.None);
            }
    
            var allKey1Values = c.AllValuesFor(key1).Select(v => v.CopyToNewArray()).ToArray();
            var allKey2Values = c.AllValuesFor(key2).Select(v => v.CopyToNewArray()).ToArray();
    
            allKey1Values.ShouldBe(key1Values);
            allKey2Values.ShouldBe(key2Values);
        }, DatabaseOpenFlags.DuplicatesSort | DatabaseOpenFlags.Create);
    }
        
    public void should_move_to_next_no_duplicate()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var values = PopulateMultipleCursorValues(c);
            var result = c.NextNoDuplicate();
            result.resultCode.ShouldBe(MDBResultCode.Success);
            result.value.Read<int>().ShouldBe(1);
        }, DatabaseOpenFlags.DuplicatesFixed | DatabaseOpenFlags.Create);
    }
    
    
    public void should_retrieve_all_values_for_key()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var key = "TestKey"u8.ToArray();
            var values = Enumerable.Range(1, 5).Select(i => UTF8.GetBytes($"value{i}")).ToArray();
    
            // Insert multiple values for the same key with DuplicateSort option
            foreach (var value in values)
            {
                c.Put(key, value, CursorPutOptions.None);
            }
    
            // Fetch all values using the AllValuesFor method
            var retrievedValues = c.AllValuesFor(key).Select(v => v.CopyToNewArray()).ToArray();
    
            // Verify all inserted values are retrieved
            retrievedValues.ShouldBe(values);
        }, DatabaseOpenFlags.DuplicatesSort | DatabaseOpenFlags.Create);
    }
    
    public void should_renew_same_transaction()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var result = c.Renew();
            result.ShouldBe(MDBResultCode.Success);
        }, transactionFlags: TransactionBeginFlags.ReadOnly); 
    }

    public void should_delete_duplicates()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var key = "TestKey"u8.ToArray();
            PopulateMultipleCursorValues(c);
            c.Set(key);
            c.DeleteDuplicateData();
            var result = c.Set(key);
            result.ShouldBe(MDBResultCode.NotFound);
        }, DatabaseOpenFlags.DuplicatesFixed | DatabaseOpenFlags.Create);  
    }

    public void can_put_batches_via_cursor_issue_155()
    {
        static LightningDatabase OpenDatabase(LightningEnvironment environment)
        {
            using var tx = environment.BeginTransaction();
            var db = tx.OpenDatabase(configuration: new DatabaseConfiguration { Flags = DatabaseOpenFlags.Create });
            tx.Commit();
            return db;
        }

        void ReproduceCoreIteration(LightningEnvironment environment, LightningDatabase db)
        {
            using var tx = environment.BeginTransaction(); //auto-disposed at end of scope
            using var cursor = tx.CreateCursor(db); //auto-disposed at end of scope

            var guid = Guid.NewGuid().ToString();
            var guidBytes = UTF8.GetBytes(guid);

            _ = cursor.Put(
                guidBytes,
                guidBytes,
                CursorPutOptions.None
            );

            tx.Commit().ThrowOnError();
        }

        using var env = CreateEnvironment();
        env.Open();
        using var db = OpenDatabase(env);

        for (var i = 0; i < 5000; i++)
        {
            ReproduceCoreIteration(env, db);
        }
        true.ShouldBeTrue("Code would be unreachable otherwise.");
    }
    
    public void count_cursor()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var key = "TestKey"u8.ToArray();
            var keys = PopulateMultipleCursorValues(c);

            c.SetRange(key);
            c.Count(out var amount);
            
            amount.ShouldBe(5);
        }, DatabaseOpenFlags.DuplicatesFixed | DatabaseOpenFlags.Create);
    }
    
    public void should_move_to_previous_duplicate()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var key = "TestKey"u8.ToArray();
            var values = PopulateMultipleCursorValues(c);
            
            // Move to last duplicate
            c.Set(key);
            c.LastDuplicate();
            
            // Now move to previous duplicate from the last one
            var result = c.PreviousDuplicate();
            result.resultCode.ShouldBe(MDBResultCode.Success);
            
            // Verify we're at the second-to-last value
            result.value.Read<int>().ShouldBe(4); // Previous of the last (values[4])
        }, DatabaseOpenFlags.DuplicatesFixed | DatabaseOpenFlags.Create);
    }
    
    public void should_test_previous_operation()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            // Create key-value pairs
            var keys = PopulateCursorValues(c);
            
            // Position at the last item
            var result = c.Last();
            result.resultCode.ShouldBe(MDBResultCode.Success);
            
            // Now test Previous which should move to the previous item
            result = c.Previous();
            result.resultCode.ShouldBe(MDBResultCode.Success);
            
            // Verify we're at the second-to-last key
            var current = c.GetCurrent();
            current.key.CopyToNewArray().ShouldBe(keys[keys.Length - 2]);
        });
    }
    
    public void should_attempt_previous_no_duplicate_operation()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            // Create key-value pairs
            var keys = PopulateCursorValues(c);
            
            // Position at a key
            c.Set(keys[2]);
            
            // Call PreviousNoDuplicate - we just check it doesn't throw,
            // we don't validate the exact behavior since it might not be fully implemented
            var (result, _, _) = c.PreviousNoDuplicate();
            result.ShouldBe(MDBResultCode.Success);
        });
    }
    
    public void should_renew_with_transaction()
    {
        using var env = CreateEnvironment();
        env.Open();
        
        // Create read-only transaction and cursor
        using var tx1 = env.BeginTransaction(TransactionBeginFlags.ReadOnly);
        using var db = tx1.OpenDatabase();
        using var cursor = tx1.CreateCursor(db);
        
        // Reset the transaction
        tx1.Reset();
        
        // Create new transaction
        using var tx2 = env.BeginTransaction(TransactionBeginFlags.ReadOnly);
        
        // Renew cursor with new transaction
        var result = cursor.Renew(tx2);
        result.ShouldBe(MDBResultCode.Success);
        cursor.Transaction.ShouldBeSameAs(tx2);
        
        // Verify cursor is usable with new transaction
        var (resultCode, _, _) = cursor.First();
        resultCode.ShouldBe(MDBResultCode.NotFound);

        // Parameterless Renew() should now renew against tx2 after reset/renew
        tx2.Reset();
        tx2.Renew().ShouldBe(MDBResultCode.Success);
        cursor.Renew().ShouldBe(MDBResultCode.Success);
        cursor.Transaction.ShouldBeSameAs(tx2);
    }

    public void should_dispose_readonly_cursor_after_transaction_reset()
    {
        using var env = CreateEnvironment();
        env.Open();

        using var tx = env.BeginTransaction(TransactionBeginFlags.ReadOnly);
        using var db = tx.OpenDatabase();
        var cursor = tx.CreateCursor(db);

        tx.Reset();

        Should.NotThrow(() => cursor.Dispose());
    }

    public void should_dispose_write_cursor_while_transaction_prepared()
    {
        using var env = CreateEnvironment();
        env.Open();

        using var tx = env.BeginTransaction();
        using var db = tx.OpenDatabase();
        var cursor = tx.CreateCursor(db);
        var valueCursor = tx.CreateValueCursor(db);
        cursor.Put("k"u8, "v"u8, CursorPutOptions.None).ShouldBe(MDBResultCode.Success);
        valueCursor.Put("k2"u8, "v2"u8).ShouldBe(MDBResultCode.Success);

        tx.Prepare().ShouldBe(MDBResultCode.Success);
        Should.NotThrow(() => cursor.Dispose());
        valueCursor.Dispose();
        tx.Commit().ShouldBe(MDBResultCode.Success);
    }
    
    public void should_put_with_span_parameters()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var keySpan = "SpanKey"u8.ToArray().AsSpan();
            var valueSpan = "SpanValue"u8.ToArray().AsSpan();
            
            // Test the Put method with ReadOnlySpan<byte> parameters
            var result = c.Put(keySpan, valueSpan, CursorPutOptions.None);
            result.ShouldBe(MDBResultCode.Success);
            
            // Verify data was stored correctly
            c.Set(keySpan);
            var current = c.GetCurrent();
            UTF8.GetString(current.value.CopyToNewArray()).ShouldBe("SpanValue");
        });
    }
    
    public void should_use_current_put_option()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            // First create a key-value pair
            var key = "TestKey"u8.ToArray();
            var initialValue = "InitialValue"u8.ToArray();
            var updatedValue = "UpdatedValue"u8.ToArray();
            
            // Put initial key/value
            var result = c.Put(key, initialValue, CursorPutOptions.None);
            result.ShouldBe(MDBResultCode.Success);
            
            // Position cursor at the key we just inserted
            c.Set(key);
            
            // Now use Current option to update the value without specifying key
            // The key parameter is ignored with Current option
            result = c.Put("ignored"u8.ToArray(), updatedValue, CursorPutOptions.Current);
            result.ShouldBe(MDBResultCode.Success);
            
            // Verify the value was updated
            c.Set(key);
            var current = c.GetCurrent();
            current.value.CopyToNewArray().ShouldBe(updatedValue);
        });
    }

    public void should_not_overwrite_with_no_overwrite_option()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            // First create a key-value pair
            var key = "TestKey"u8.ToArray();
            var initialValue = "InitialValue"u8.ToArray();
            var newValue = "NewValue"u8.ToArray();
            
            // Put initial key/value
            var result = c.Put(key, initialValue, CursorPutOptions.None);
            result.ShouldBe(MDBResultCode.Success);
            
            // Try to put same key with NoOverwrite option
            result = c.Put(key, newValue, CursorPutOptions.NoOverwrite);
            result.ShouldBe(MDBResultCode.KeyExist);
            
            // Verify original value is unchanged
            c.Set(key);
            var current = c.GetCurrent();
            current.value.CopyToNewArray().ShouldBe(initialValue);
        });
    }

    public void should_test_no_duplicate_data_option()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            // Set up a key with multiple values
            var key = "TestKey"u8.ToArray();
            var value1 = "Value1"u8.ToArray();
            var value2 = "Value2"u8.ToArray();
            
            // Add first value
            var result = c.Put(key, value1, CursorPutOptions.None);
            result.ShouldBe(MDBResultCode.Success);
            
            // Add second value
            result = c.Put(key, value2, CursorPutOptions.None);
            result.ShouldBe(MDBResultCode.Success);
            
            // Try to add the first value again with NoDuplicateData option
            result = c.Put(key, value1, CursorPutOptions.NoDuplicateData);
            result.ShouldBe(MDBResultCode.KeyExist);
            
            // Add a new value with NoDuplicateData option should succeed
            var value3 = "Value3"u8.ToArray();
            result = c.Put(key, value3, CursorPutOptions.NoDuplicateData);
            result.ShouldBe(MDBResultCode.Success);
        }, DatabaseOpenFlags.DuplicatesSort | DatabaseOpenFlags.Create);
    }

    public void should_append_data_with_append_option()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            // Create sorted keys
            var keys = Enumerable.Range(1, 5)
                .Select(i => UTF8.GetBytes($"key{i:D5}"))
                .ToArray();
            
            // Insert keys in order with AppendData option
            foreach (var key in keys)
            {
                var result = c.Put(key, key, CursorPutOptions.AppendData);
                result.ShouldBe(MDBResultCode.Success);
            }
            
            // Verify all keys were inserted correctly
            c.First();
            for (int i = 0; i < keys.Length; i++)
            {
                var current = c.GetCurrent();
                current.key.CopyToNewArray().ShouldBe(keys[i]);
                current.value.CopyToNewArray().ShouldBe(keys[i]);
                
                if (i < keys.Length - 1)
                    c.Next();
            }
        });
    }

    public void should_append_duplicate_data_with_append_duplicate_option()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var key = "TestKey"u8.ToArray();
            var values = Enumerable.Range(1, 5)
                .Select(i => UTF8.GetBytes($"value{i:D5}"))
                .ToArray();
            
            // Put the key once
            var result = c.Put(key, values[0], CursorPutOptions.None);
            result.ShouldBe(MDBResultCode.Success);
            
            // Now append duplicate values in order
            for (int i = 1; i < values.Length; i++)
            {
                result = c.Put(key, values[i], CursorPutOptions.AppendDuplicateData);
                result.ShouldBe(MDBResultCode.Success);
            }
            
            // Verify all values were inserted for the key
            c.Set(key);
            var allValues = c.AllValuesFor(key).Select(v => v.CopyToNewArray()).ToArray();
            allValues.Length.ShouldBe(values.Length);
        }, DatabaseOpenFlags.DuplicatesSort | DatabaseOpenFlags.Create);
    }

    public void should_test_multiple_data_option()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var key = "TestKey"u8.ToArray();
            var values = Enumerable.Range(1, 5)
                .Select(i => BitConverter.GetBytes(i)) // Use fixed-size values
                .ToArray();
            
            // Put multiple values in one operation
            var result = c.Put(key, values);
            result.ShouldBe(MDBResultCode.Success);
            
            // Verify the values were stored
            c.Set(key);
            var (resultCode, _, value) = c.GetMultiple();
            resultCode.ShouldBe(MDBResultCode.Success);
            
            // Verify we can split the data into individual values
            var data = value.CopyToNewArray();
            data.Length.ShouldBe(values.Sum(v => v.Length));
        }, DatabaseOpenFlags.DuplicatesFixed | DatabaseOpenFlags.Create);
    }

    public void should_put_multiple_exceeding_stackalloc_threshold()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var key = "LargeMultiKey"u8.ToArray();
            // 100 * 4 bytes = 400 bytes > 256-byte stackalloc threshold (exercises ArrayPool path)
            var values = Enumerable.Range(1, 100)
                .Select(BitConverter.GetBytes)
                .ToArray();

            var result = c.Put(key, values);
            result.ShouldBe(MDBResultCode.Success);

            c.Set(key).ShouldBe(MDBResultCode.Success);
            c.Count(out var count).ShouldBe(MDBResultCode.Success);
            count.ShouldBe(100);

            var stored = c.AllValuesFor(key).Select(v => v.Read<int>()).ToArray();
            stored.ShouldBe(Enumerable.Range(1, 100).ToArray());
        }, DatabaseOpenFlags.DuplicatesFixed | DatabaseOpenFlags.Create);
    }

    public void put_multiple_should_throw_on_mismatched_value_lengths()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var key = "TestKey"u8.ToArray();
            byte[][] shorterSecond = [new byte[8], new byte[4]];
            byte[][] longerSecond = [new byte[4], new byte[8]];

            Should.Throw<ArgumentException>(() => c.Put(key, shorterSecond));
            Should.Throw<ArgumentException>(() => c.Put(key, longerSecond));
        }, DatabaseOpenFlags.DuplicatesFixed | DatabaseOpenFlags.Create);
    }

    public void put_multiple_should_throw_on_null_arguments()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var key = "TestKey"u8.ToArray();
            byte[][] valuesWithNull = [BitConverter.GetBytes(1), null!];

            Should.Throw<ArgumentNullException>(() => c.Put(null!, [BitConverter.GetBytes(1)]));
            Should.Throw<ArgumentNullException>(() => c.Put(key, (byte[][])null!));
            Should.Throw<ArgumentNullException>(() => c.Put(key, valuesWithNull));
        }, DatabaseOpenFlags.DuplicatesFixed | DatabaseOpenFlags.Create);
    }

    public void put_multiple_with_empty_values_returns_bad_command()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var key = "TestKey"u8.ToArray();
            var result = c.Put(key, Array.Empty<byte[]>());
            result.ShouldBe(MDBResultCode.BadCommand);
        }, DatabaseOpenFlags.DuplicatesFixed | DatabaseOpenFlags.Create);
    }

    public void all_values_for_missing_key_returns_empty_on_empty_database()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            var count = 0;
            foreach (var _ in c.AllValuesFor("missing"u8))
                count++;

            count.ShouldBe(0);
        }, DatabaseOpenFlags.DuplicatesSort | DatabaseOpenFlags.Create);
    }

    public void all_values_for_missing_key_returns_empty_when_other_keys_exist()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            c.Put("key2"u8, "v1"u8, CursorPutOptions.None).ShouldBe(MDBResultCode.Success);
            c.Put("key2"u8, "v2"u8, CursorPutOptions.None).ShouldBe(MDBResultCode.Success);
            c.Put("key4"u8, "v3"u8, CursorPutOptions.None).ShouldBe(MDBResultCode.Success);

            // Missing key before, between, and after existing keys must all yield 0 items
            c.AllValuesFor("key1"u8).Select(v => v.CopyToNewArray()).ToArray().ShouldBeEmpty();
            c.AllValuesFor("key3"u8).Select(v => v.CopyToNewArray()).ToArray().ShouldBeEmpty();
            c.AllValuesFor("key5"u8).Select(v => v.CopyToNewArray()).ToArray().ShouldBeEmpty();
        }, DatabaseOpenFlags.DuplicatesSort | DatabaseOpenFlags.Create);
    }

    public void all_values_for_single_value_key_returns_one_item()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            c.Put("onlyOne"u8, "val"u8, CursorPutOptions.None).ShouldBe(MDBResultCode.Success);
            c.Put("other"u8, "otherVal"u8, CursorPutOptions.None).ShouldBe(MDBResultCode.Success);

            var values = c.AllValuesFor("onlyOne"u8).Select(v => v.CopyToNewArray()).ToArray();
            values.Length.ShouldBe(1);
            values[0].ShouldBe("val"u8.ToArray());
        }, DatabaseOpenFlags.DuplicatesSort | DatabaseOpenFlags.Create);
    }

    public void should_put_and_get_multiple_with_typed_spans_across_pages()
    {
        using var env = CreateEnvironment(config: new EnvironmentConfiguration { PageSize = 4096 });
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            // 2500 * 4 bytes = 10000 bytes -> guaranteed to span multiple 4KB LMDB pages
            var expected = Enumerable.Range(1, 2500).ToArray();
            c.PutMultiple("multi"u8, expected.AsSpan(), out var stored, CursorPutOptions.AppendDuplicateData)
                .ShouldBe(MDBResultCode.Success);
            stored.ShouldBe(expected.Length);

            // Forward page iteration via GetMultiple<int> + NextMultiple<int>
            c.Set("multi"u8).ShouldBe(MDBResultCode.Success);
            var forwardPages = new System.Collections.Generic.List<int[]>();
            var rc = c.GetMultiple<int>(out var page);
            while (rc == MDBResultCode.Success)
            {
                forwardPages.Add(page.ToArray());
                rc = c.NextMultiple<int>(out page);
            }
            rc.ShouldBe(MDBResultCode.NotFound);
            forwardPages.Count.ShouldBeGreaterThan(1);
            forwardPages.SelectMany(p => p).ToArray().ShouldBe(expected);

            // Backward page iteration via PreviousMultiple<int> starting from the last page
            // (after forward scan reached EOF on the last page, PreviousMultiple steps to each preceding page)
            var backwardPages = new System.Collections.Generic.List<int[]> { forwardPages[^1] };
            while ((rc = c.PreviousMultiple<int>(out page)) == MDBResultCode.Success)
            {
                backwardPages.Add(page.ToArray());
            }
            rc.ShouldBe(MDBResultCode.NotFound);
            backwardPages.Count.ShouldBe(forwardPages.Count);
            backwardPages.Reverse();
            backwardPages.SelectMany(p => p).ToArray().ShouldBe(expected);
        }, DatabaseOpenFlags.DuplicatesFixed | DatabaseOpenFlags.IntegerDuplicates | DatabaseOpenFlags.Create);
    }

    public void should_put_multiple_with_raw_byte_span_and_validate_arguments()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            // 3 fixed 3-byte elements packed contiguously
            byte[] packed = [1, 2, 3, 4, 5, 6, 7, 8, 9];
            c.PutMultiple("raw"u8, packed, elementSize: 3, out var stored).ShouldBe(MDBResultCode.Success);
            stored.ShouldBe(3);

            c.Set("raw"u8).ShouldBe(MDBResultCode.Success);
            c.GetMultiple(out var bytes).ShouldBe(MDBResultCode.Success);
            bytes.SequenceEqual(packed).ShouldBeTrue();

            Should.Throw<ArgumentOutOfRangeException>(() => c.PutMultiple("raw"u8, packed, elementSize: 0));
            Should.Throw<ArgumentOutOfRangeException>(() => c.PutMultiple("raw"u8, packed, elementSize: -1));
            Should.Throw<ArgumentException>(() => c.PutMultiple("raw"u8, packed, elementSize: 4));
        }, DatabaseOpenFlags.DuplicatesFixed | DatabaseOpenFlags.Create);
    }

    public void put_multiple_reports_partial_items_stored_on_duplicate_error()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            int[] initial = [1, 2];
            c.PutMultiple("dup"u8, initial.AsSpan()).ShouldBe(MDBResultCode.Success);

            // 3 succeeds, then 2 collides with NoDuplicateData -> itemsStored == 1
            int[] batch = [3, 2, 4];
            var rc = c.PutMultiple("dup"u8, batch.AsSpan(), out var itemsStored, CursorPutOptions.NoDuplicateData);
            rc.ShouldBe(MDBResultCode.KeyExist);
            itemsStored.ShouldBe(1);
        }, DatabaseOpenFlags.DuplicatesFixed | DatabaseOpenFlags.IntegerDuplicates | DatabaseOpenFlags.Create);
    }

    public void all_fixed_values_and_pages_handle_missing_single_and_multipage_keys()
    {
        using var env = CreateEnvironment(config: new EnvironmentConfiguration { PageSize = 4096 });
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            // Single-item key (exercises LMDB's 1-item MDB_GET_MULTIPLE quirk)
            int[] single = [42];
            c.PutMultiple("k2_single"u8, single.AsSpan()).ShouldBe(MDBResultCode.Success);

            // Multi-page key (2500 ints = 10000 bytes -> spans multiple 4KB pages)
            var multi = Enumerable.Range(100, 2500).ToArray();
            c.PutMultiple("k4_multi"u8, multi.AsSpan()).ShouldBe(MDBResultCode.Success);

            // Missing keys (before, between, after)
            c.AllFixedValuesFor<int>("k1_missing"u8).ToArray().ShouldBeEmpty();
            c.AllFixedValuesFor<int>("k3_missing"u8).ToArray().ShouldBeEmpty();
            c.AllFixedValuesFor<int>("k5_missing"u8).ToArray().ShouldBeEmpty();

            var missingPageCount = 0;
            foreach (var _ in c.AllFixedValuePagesFor<int>("k1_missing"u8))
                missingPageCount++;
            missingPageCount.ShouldBe(0);

            // Single-item key via AllFixedValuesFor<int> and AllFixedValuePagesFor<int>
            var singleResult = new System.Collections.Generic.List<int>();
            foreach (var v in c.AllFixedValuesFor<int>("k2_single"u8))
                singleResult.Add(v);
            singleResult.ToArray().ShouldBe(single);

            var singlePageResult = new System.Collections.Generic.List<int>();
            var singlePages = 0;
            foreach (var page in c.AllFixedValuePagesFor<int>("k2_single"u8))
            {
                singlePages++;
                foreach (var v in page)
                    singlePageResult.Add(v);
            }
            singlePages.ShouldBe(1);
            singlePageResult.ToArray().ShouldBe(single);

            // Multi-page key via AllFixedValuesFor<int> and AllFixedValuePagesFor<int>
            var multiResult = new System.Collections.Generic.List<int>(multi.Length);
            foreach (var v in c.AllFixedValuesFor<int>("k4_multi"u8))
                multiResult.Add(v);
            multiResult.ToArray().ShouldBe(multi);

            var multiPageResult = new System.Collections.Generic.List<int>(multi.Length);
            var multiPages = 0;
            foreach (var page in c.AllFixedValuePagesFor<int>("k4_multi"u8))
            {
                multiPages++;
                foreach (var v in page)
                    multiPageResult.Add(v);
            }
            multiPages.ShouldBeGreaterThan(1);
            multiPageResult.ToArray().ShouldBe(multi);

            // Wrong element size (sizeof(long) = 8 vs 4-byte single item) throws
            Should.Throw<InvalidOperationException>(() => c.AllFixedValuesFor<long>("k2_single"u8));
        }, DatabaseOpenFlags.DuplicatesFixed | DatabaseOpenFlags.IntegerDuplicates | DatabaseOpenFlags.Create);
    }

    public void all_fixed_values_throws_incompatible_on_non_dupfixed_database()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            c.Put("k"u8, BitConverter.GetBytes(1), CursorPutOptions.None).ShouldBe(MDBResultCode.Success);
            Should.Throw<LightningException>(() => c.AllFixedValuesFor<int>("k"u8))
                .StatusCode.ShouldBe((int)MDBResultCode.Incompatible);
        }, DatabaseOpenFlags.DuplicatesSort | DatabaseOpenFlags.Create);
    }

    public void cursor_reserve_writes_and_updates_values_zero_copy()
    {
        using var env = CreateEnvironment(config: new EnvironmentConfiguration { PageSize = 4096 });
        env.Open();

        using (var tx = env.BeginTransaction())
        using (var db = tx.OpenDatabase())
        {
            using (var c = tx.CreateCursor(db))
            {
                c.Reserve("a"u8, 5, out var buf1, CursorPutOptions.AppendData).ShouldBe(MDBResultCode.Success);
                "first"u8.CopyTo(buf1);

                // Replace current item in place via CursorPutOptions.Current
                c.Reserve("a"u8, 5, out var bufUpdated, CursorPutOptions.Current).ShouldBe(MDBResultCode.Success);
                "AFTER"u8.CopyTo(bufUpdated);

                // NoOverwrite returns KeyExist with empty span
                c.Reserve("a"u8, 5, out var conflictBuf, CursorPutOptions.NoOverwrite)
                    .ShouldBe(MDBResultCode.KeyExist);
                conflictBuf.IsEmpty.ShouldBeTrue();

                // Large overflow-page value
                c.Reserve("b"u8, 9000, out var bigBuf, CursorPutOptions.AppendData).ShouldBe(MDBResultCode.Success);
                bigBuf.Fill(0xAB);

                Should.Throw<ArgumentOutOfRangeException>(() => c.Reserve("c"u8, -5, out _));
            }

            tx.Commit().ShouldBe(MDBResultCode.Success);
        }

        using (var rtx = env.BeginTransaction(TransactionBeginFlags.ReadOnly))
        using (var db = rtx.OpenDatabase())
        {
            rtx.TryGetSpan(db, "a"u8, out var v1).ShouldBeTrue();
            v1.SequenceEqual("AFTER"u8).ShouldBeTrue();

            rtx.TryGetSpan(db, "b"u8, out var v2).ShouldBeTrue();
            v2.Length.ShouldBe(9000);
            v2[0].ShouldBe((byte)0xAB);
            v2[^1].ShouldBe((byte)0xAB);
        }
    }

    public void cursor_set_setkey_setrange_and_getbothrange_return_spans_in_single_call()
    {
        using var env = CreateEnvironment();
        env.Open();
        env.RunCursorScenario((_, _, c) =>
        {
            c.Put("k2"u8, "v1"u8, CursorPutOptions.None).ShouldBe(MDBResultCode.Success);
            c.Put("k2"u8, "v3"u8, CursorPutOptions.None).ShouldBe(MDBResultCode.Success);
            c.Put("k4"u8, "v9"u8, CursorPutOptions.None).ShouldBe(MDBResultCode.Success);

            // Set(..., out value)
            c.Set("k2"u8, out var setVal).ShouldBe(MDBResultCode.Success);
            setVal.SequenceEqual("v1"u8).ShouldBeTrue();
            c.Set("k3"u8, out var missSetVal).ShouldBe(MDBResultCode.NotFound);
            missSetVal.IsEmpty.ShouldBeTrue();

            // SetKey(..., out matchedKey, out value)
            c.SetKey("k4"u8, out var skKey, out var skVal).ShouldBe(MDBResultCode.Success);
            skKey.SequenceEqual("k4"u8).ShouldBeTrue();
            skVal.SequenceEqual("v9"u8).ShouldBeTrue();
            c.SetKey("k3"u8, out var missSkKey, out var missSkVal).ShouldBe(MDBResultCode.NotFound);
            missSkKey.IsEmpty.ShouldBeTrue();
            missSkVal.IsEmpty.ShouldBeTrue();

            // Legacy tuple SetKey on miss must not return a dangling pointer
            var (missRc, missTupleKey, missTupleVal) = c.SetKey("k3"u8);
            missRc.ShouldBe(MDBResultCode.NotFound);
            missTupleKey.IsEmpty.ShouldBeTrue();
            missTupleVal.IsEmpty.ShouldBeTrue();

            // SetRange(..., out matchedKey, out value)
            c.SetRange("k3"u8, out var srKey, out var srVal).ShouldBe(MDBResultCode.Success);
            srKey.SequenceEqual("k4"u8).ShouldBeTrue();
            srVal.SequenceEqual("v9"u8).ShouldBeTrue();
            c.SetRange("k9"u8, out var missSrKey, out var missSrVal).ShouldBe(MDBResultCode.NotFound);
            missSrKey.IsEmpty.ShouldBeTrue();
            missSrVal.IsEmpty.ShouldBeTrue();

            // GetBothRange(..., out matchedValue)
            c.GetBothRange("k2"u8, "v2"u8, out var gbrVal).ShouldBe(MDBResultCode.Success);
            gbrVal.SequenceEqual("v3"u8).ShouldBeTrue();
            c.GetBothRange("k2"u8, "v9"u8, out var missGbrVal).ShouldBe(MDBResultCode.NotFound);
            missGbrVal.IsEmpty.ShouldBeTrue();
        }, DatabaseOpenFlags.DuplicatesSort | DatabaseOpenFlags.Create);
    }

    public void cursor_is_database_distinguishes_named_subdatabases_from_regular_records()
    {
        using var env = CreateEnvironment(config: new EnvironmentConfiguration { MaxDatabases = 4 });
        env.Open();

        using (var tx = env.BeginTransaction())
        {
            using var q1 = tx.OpenDatabase("queue_a", new DatabaseConfiguration { Flags = DatabaseOpenFlags.Create });
            using var q2 = tx.OpenDatabase("queue_b", new DatabaseConfiguration { Flags = DatabaseOpenFlags.Create });
            tx.Put(q1, "msg1"u8, "payload1"u8).ShouldBe(MDBResultCode.Success);
            tx.Commit().ShouldBe(MDBResultCode.Success);
        }

        using (var rtx = env.BeginTransaction(TransactionBeginFlags.ReadOnly))
        {
            // Main DB holds the named sub-database records
            using var mainDb = rtx.OpenDatabase();
            using var mainCursor = rtx.CreateCursor(mainDb);
            mainCursor.IsDatabase.ShouldBeFalse(); // uninitialized

            var dbNames = new System.Collections.Generic.List<string>();
            while (mainCursor.Next() is (MDBResultCode.Success, var key, _))
            {
                mainCursor.IsDatabase.ShouldBeTrue();
                dbNames.Add(UTF8.GetString(key.AsSpan().TrimEnd((byte)0)));
            }
            dbNames.ShouldBe(["queue_a", "queue_b"]);

            // Regular records inside queue_a are NOT sub-databases
            using var q1 = rtx.OpenDatabase("queue_a");
            using var q1Cursor = rtx.CreateCursor(q1);
            q1Cursor.First().resultCode.ShouldBe(MDBResultCode.Success);
            q1Cursor.IsDatabase.ShouldBeFalse();
        }
    }

    public void value_cursor_supports_navigation_prefix_scan_and_mutations()
    {
        using var env = CreateEnvironment();
        env.Open();

        using (var tx = env.BeginTransaction())
        using (var db = tx.OpenDatabase())
        {
            using (var c = tx.CreateValueCursor(db))
            {
                c.Put("a:1"u8, "v1"u8).ShouldBe(MDBResultCode.Success);
                c.Put("a:2"u8, "v2"u8).ShouldBe(MDBResultCode.Success);
                c.Put("b:1"u8, "v3"u8).ShouldBe(MDBResultCode.Success);

                // Reserve directly through value cursor
                c.Reserve("b:2"u8, 2, out var buf).ShouldBe(MDBResultCode.Success);
                "v4"u8.CopyTo(buf);

                // Forward iteration via TryMoveNext
                var all = new System.Collections.Generic.List<(string k, string v)>();
                c.First().ShouldBe(MDBResultCode.Success);
                do
                {
                    all.Add((UTF8.GetString(c.CurrentKey), UTF8.GetString(c.CurrentValue)));
                } while (c.TryMoveNext());
                all.ShouldBe([("a:1", "v1"), ("a:2", "v2"), ("b:1", "v3"), ("b:2", "v4")]);

                // Prefix scan using TrySetRange (single P/Invoke for first match!)
                var bItems = new System.Collections.Generic.List<string>();
                if (c.TrySetRange("b:"u8))
                {
                    do
                    {
                        if (!c.CurrentKey.StartsWith("b:"u8))
                            break;
                        bItems.Add(UTF8.GetString(c.CurrentValue));
                    } while (c.TryMoveNext());
                }
                bItems.ShouldBe(["v3", "v4"]);

                // Reverse scan via TryMoveLast + TryMovePrevious
                var reversed = new System.Collections.Generic.List<string>();
                if (c.TryMoveLast())
                {
                    do
                    {
                        reversed.Add(UTF8.GetString(c.CurrentKey));
                    } while (c.TryMovePrevious());
                }
                reversed.ShouldBe(["b:2", "b:1", "a:2", "a:1"]);

                // Delete via value cursor
                c.TrySetKey("a:2"u8).ShouldBeTrue();
                c.Delete().ShouldBe(MDBResultCode.Success);
                c.TrySetKey("a:2"u8).ShouldBeFalse();
                c.CurrentKey.IsEmpty.ShouldBeTrue();
                c.CurrentValue.IsEmpty.ShouldBeTrue();
            }

            tx.Commit().ShouldBe(MDBResultCode.Success);
        }

        // Verify post-commit read + Renew + Reset disposal
        using (var rtx = env.BeginTransaction(TransactionBeginFlags.ReadOnly))
        using (var db = rtx.OpenDatabase())
        using (var c = rtx.CreateValueCursor(db))
        {
            var count = 0;
            while (c.TryMoveNext())
                count++;
            count.ShouldBe(3);

            rtx.Reset();
            rtx.Renew().ShouldBe(MDBResultCode.Success);
            c.Renew().ShouldBe(MDBResultCode.Success);
            c.TryMoveFirst().ShouldBeTrue();
            c.CurrentKey.SequenceEqual("a:1"u8).ShouldBeTrue();

            rtx.Reset();
            // Dispose runs here while rtx is Reset (must close cleanly)
        }
    }

    public void value_cursor_supports_duplicates_multi_value_and_is_database()
    {
        using var env = CreateEnvironment(config: new EnvironmentConfiguration { MaxDatabases = 4, PageSize = 4096 });
        env.Open();

        using (var tx = env.BeginTransaction())
        {
            using var dupDb = tx.OpenDatabase("dups", new DatabaseConfiguration
            {
                Flags = DatabaseOpenFlags.Create | DatabaseOpenFlags.DuplicatesFixed | DatabaseOpenFlags.IntegerDuplicates
            });

            using (var c = tx.CreateValueCursor(dupDb))
            {
                var batch = Enumerable.Range(1, 1500).ToArray();
                c.PutMultiple("nums"u8, batch.AsSpan(), out var stored, CursorPutOptions.AppendDuplicateData)
                    .ShouldBe(MDBResultCode.Success);
                stored.ShouldBe(1500);

                c.TrySetKey("nums"u8).ShouldBeTrue();
                c.Count(out var dupCount).ShouldBe(MDBResultCode.Success);
                dupCount.ShouldBe(1500);

                var read = new System.Collections.Generic.List<int>(1500);
                var rc = c.GetMultiple<int>(out var page);
                var pages = 0;
                while (rc == MDBResultCode.Success)
                {
                    pages++;
                    foreach (var n in page)
                        read.Add(n);
                    rc = c.NextMultiple<int>(out page);
                }
                rc.ShouldBe(MDBResultCode.NotFound);
                pages.ShouldBeGreaterThan(1);
                read.ToArray().ShouldBe(batch);

                c.TryGetBothRange("nums"u8, BitConverter.GetBytes(500)).ShouldBeTrue();
                c.Value.Read<int>().ShouldBe(500);
            }

            tx.Commit().ShouldBe(MDBResultCode.Success);
        }

        // Verify IsDatabase on main DB via value cursor
        using (var rtx = env.BeginTransaction(TransactionBeginFlags.ReadOnly))
        using (var mainDb = rtx.OpenDatabase())
        using (var c = rtx.CreateValueCursor(mainDb))
        {
            c.TryMoveFirst().ShouldBeTrue();
            c.IsDatabase.ShouldBeTrue();
            UTF8.GetString(c.CurrentKey.TrimEnd((byte)0)).ShouldBe("dups");
        }
    }

    public void value_cursor_write_post_commit_dispose_and_default_dispose_are_safe()
    {
        using var env = CreateEnvironment();
        env.Open();

        using (var tx = env.BeginTransaction())
        using (var db = tx.OpenDatabase())
        using (var c = tx.CreateValueCursor(db))
        {
            c.Put("k"u8, "v"u8).ShouldBe(MDBResultCode.Success);
            tx.Commit().ShouldBe(MDBResultCode.Success);
            // c.Dispose() runs after tx.Commit() - must not double-free
        }

        // Default struct Dispose is a safe no-op
        var defaultCursor = default(LightningValueCursor);
        defaultCursor.Dispose();
    }
}
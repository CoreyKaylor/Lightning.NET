using System;
using System.IO;
using System.Linq;
using BenchmarkDotNet.Attributes;

namespace LightningDB.Benchmarks;

[MemoryDiagnoser]
public class MultiValueBenchmarks
{
    private static readonly byte[] Key = "MultiKey"u8.ToArray();

    [Params(100, 1000)]
    public int DuplicateCount { get; set; }

    private LightningEnvironment _env = null!;
    private LightningDatabase _db = null!;
    private long[] _typedValues = null!;
    private byte[][] _jaggedValues = null!;

    [GlobalSetup]
    public void GlobalSetup()
    {
        const string path = "MultiValueBenchDir";
        if (Directory.Exists(path))
            Directory.Delete(path, true);

        _env = new LightningEnvironment(path)
        {
            MaxDatabases = 2,
            MapSize = 64 * 1024 * 1024
        };
        _env.Open();

        _typedValues = Enumerable.Range(1, DuplicateCount).Select(i => (long)i).ToArray();
        _jaggedValues = _typedValues.Select(BitConverter.GetBytes).ToArray();

        using var tx = _env.BeginTransaction();
        _db = tx.OpenDatabase("dupfixed", new DatabaseConfiguration
        {
            Flags = DatabaseOpenFlags.Create | DatabaseOpenFlags.DuplicatesFixed | DatabaseOpenFlags.IntegerDuplicates
        });
        using (var cursor = tx.CreateValueCursor(_db))
        {
            cursor.PutMultiple(Key, _typedValues.AsSpan(), CursorPutOptions.AppendDuplicateData).ThrowOnError();
        }
        tx.Commit().ThrowOnError();
    }

    [GlobalCleanup]
    public void GlobalCleanup()
    {
        _db.Dispose();
        _env.Dispose();
    }

    [Benchmark(Baseline = true)]
    public long ReadAllValuesFor()
    {
        using var tx = _env.BeginTransaction(TransactionBeginFlags.ReadOnly);
        using var cursor = tx.CreateCursor(_db);

        var sum = 0L;
        foreach (var value in cursor.AllValuesFor(Key))
            sum += value.Read<long>();

        return sum;
    }

    [Benchmark]
    public long ReadAllFixedValuesFor()
    {
        using var tx = _env.BeginTransaction(TransactionBeginFlags.ReadOnly);
        using var cursor = tx.CreateCursor(_db);

        var sum = 0L;
        foreach (var value in cursor.AllFixedValuesFor<long>(Key))
            sum += value;

        return sum;
    }

    [Benchmark]
    public long ReadAllFixedValuePagesFor()
    {
        using var tx = _env.BeginTransaction(TransactionBeginFlags.ReadOnly);
        using var cursor = tx.CreateCursor(_db);

        var sum = 0L;
        foreach (var page in cursor.AllFixedValuePagesFor<long>(Key))
        {
            for (var i = 0; i < page.Length; i++)
                sum += page[i];
        }

        return sum;
    }

    [Benchmark]
    public long ReadValueCursorGetMultiple()
    {
        using var tx = _env.BeginTransaction(TransactionBeginFlags.ReadOnly);
        using var cursor = tx.CreateValueCursor(_db);

        var sum = 0L;
        if (cursor.Set(Key) == MDBResultCode.Success)
        {
            var rc = cursor.GetMultiple<long>(out var page);
            while (rc == MDBResultCode.Success)
            {
                for (var i = 0; i < page.Length; i++)
                    sum += page[i];
                rc = cursor.NextMultiple<long>(out page);
            }
        }

        return sum;
    }

    [Benchmark]
    public MDBResultCode WritePutJaggedByteArray()
    {
        using var tx = _env.BeginTransaction();
        using var cursor = tx.CreateCursor(_db);

        var rc = cursor.Put(Key, _jaggedValues);
        tx.Abort();
        return rc;
    }

    [Benchmark]
    public MDBResultCode WritePutMultipleSpan()
    {
        using var tx = _env.BeginTransaction();
        using var cursor = tx.CreateValueCursor(_db);

        var rc = cursor.PutMultiple(Key, _typedValues.AsSpan());
        tx.Abort();
        return rc;
    }
}

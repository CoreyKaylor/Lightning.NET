using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace LightningDB;

/// <summary>
/// An allocation-free enumerable over the key/value pairs of a <see cref="LightningCursor"/>,
/// advancing with <see cref="LightningCursor.Next"/> on each step (starting from the first entry
/// if the cursor is unpositioned, or the entry after the cursor's current position). foreach binds
/// to the struct enumerator with no allocations; the <see cref="IEnumerable{T}"/> implementation
/// is available for LINQ at the cost of boxing the enumerator.
/// </summary>
#if NET5_0_OR_GREATER
[SkipLocalsInit]
#endif
public readonly struct CursorEnumerable : IEnumerable<(MDBValue key, MDBValue value)>
{
    private readonly LightningCursor _cursor;

    internal CursorEnumerable(LightningCursor cursor)
    {
        _cursor = cursor;
    }

    public Enumerator GetEnumerator() => new(_cursor);

    IEnumerator<(MDBValue key, MDBValue value)> IEnumerable<(MDBValue key, MDBValue value)>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public struct Enumerator : IEnumerator<(MDBValue key, MDBValue value)>
    {
        private readonly LightningCursor _cursor;
        private (MDBValue key, MDBValue value) _current;

        internal Enumerator(LightningCursor cursor)
        {
            _cursor = cursor;
            _current = default;
        }

        public bool MoveNext()
        {
            var resultCode = _cursor.NextRaw(out var key, out var value);
            if (resultCode == MDBResultCode.Success)
            {
                _current = (key, value);
                return true;
            }
            resultCode.ThrowOnReadError();
            return false;
        }

        public (MDBValue key, MDBValue value) Current => _current;

        object IEnumerator.Current => Current;

        public void Reset() => throw new NotSupportedException();

        //the cursor's lifetime belongs to the caller
        public void Dispose()
        {
        }
    }
}

/// <summary>
/// An allocation-free enumerable over the duplicate values for the key a <see cref="LightningCursor"/>
/// is positioned on. Requires MDB_DUPSORT. foreach binds to the struct enumerator with no allocations;
/// the <see cref="IEnumerable{T}"/> implementation is available for LINQ at the cost of boxing the enumerator.
/// </summary>
#if NET5_0_OR_GREATER
[SkipLocalsInit]
#endif
public readonly struct CursorDuplicateValuesEnumerable : IEnumerable<MDBValue>
{
    private readonly LightningCursor? _cursor;
    private readonly MDBValue _firstValue;

    internal CursorDuplicateValuesEnumerable(LightningCursor cursor, MDBValue firstValue)
    {
        _cursor = cursor;
        _firstValue = firstValue;
    }

    public Enumerator GetEnumerator() => new(_cursor, _firstValue);

    IEnumerator<MDBValue> IEnumerable<MDBValue>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public struct Enumerator : IEnumerator<MDBValue>
    {
        private readonly LightningCursor? _cursor;
        private readonly MDBValue _firstValue;
        private MDBValue _current;
        private bool _started;

        internal Enumerator(LightningCursor? cursor, MDBValue firstValue)
        {
            _cursor = cursor;
            _firstValue = firstValue;
            _current = default;
            _started = false;
        }

        public bool MoveNext()
        {
            if (_cursor is null)
                return false;

            if (!_started)
            {
                _started = true;
                _current = _firstValue;
                return true;
            }
            var resultCode = _cursor.NextDuplicateValue(out var value);
            if (resultCode == MDBResultCode.Success)
            {
                _current = value;
                return true;
            }
            resultCode.ThrowOnReadError();
            return false;
        }

        public MDBValue Current => _current;

        object IEnumerator.Current => Current;

        public void Reset() => throw new NotSupportedException();

        //the cursor's lifetime belongs to the caller
        public void Dispose()
        {
        }
    }
}

/// <summary>
/// An allocation-free, page-batched enumerable over fixed-size duplicate values for a key in an
/// <see cref="DatabaseOpenFlags.DuplicatesFixed"/> database. Reads up to a full page per native call
/// via MDB_GET_MULTIPLE / MDB_NEXT_MULTIPLE (1 P/Invoke per page instead of 1 per item) and handles
/// LMDB's single-item MDB_GET_MULTIPLE behavior transparently.
/// </summary>
#if NET5_0_OR_GREATER
[SkipLocalsInit]
#endif
public readonly struct CursorFixedValuesEnumerable<T> : IEnumerable<T> where T : unmanaged
{
    private readonly LightningCursor? _cursor;
    private readonly MDBValue _firstPage;
    private readonly bool _hasMorePages;

    internal CursorFixedValuesEnumerable(LightningCursor cursor, MDBValue firstPage, bool hasMorePages)
    {
        _cursor = cursor;
        _firstPage = firstPage;
        _hasMorePages = hasMorePages;
    }

    public Enumerator GetEnumerator() => new(_cursor, _firstPage, _hasMorePages);

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public unsafe struct Enumerator : IEnumerator<T>
    {
        private readonly LightningCursor? _cursor;
        private MDBValue _currentPage;
        private int _index;
        private int _count;
        private bool _hasMorePages;
        private T _current;

        internal Enumerator(LightningCursor? cursor, MDBValue firstPage, bool hasMorePages)
        {
            _cursor = cursor;
            _currentPage = firstPage;
            _index = 0;
            _count = firstPage.IsEmpty ? 0 : firstPage.Length / sizeof(T);
            _hasMorePages = hasMorePages;
            _current = default;
        }

        public bool MoveNext()
        {
            if (_index < _count)
            {
                _current = Unsafe.ReadUnaligned<T>(_currentPage.data + ((nint)_index * sizeof(T)));
                _index++;
                return true;
            }

            if (!_hasMorePages || _cursor is null)
                return false;

            var resultCode = _cursor.NextMultipleRaw(out var nextPage);
            if (resultCode == MDBResultCode.Success)
            {
                var span = LightningCursor.CastFixedValues<T>(nextPage.AsSpan());
                if (span.IsEmpty)
                {
                    _hasMorePages = false;
                    return false;
                }

                _currentPage = nextPage;
                _count = span.Length;
                _index = 1;
                _current = span[0];
                return true;
            }

            _hasMorePages = false;
            resultCode.ThrowOnReadError();
            return false;
        }

        public T Current => _current;

        object IEnumerator.Current => Current;

        public void Reset() => throw new NotSupportedException();

        //the cursor's lifetime belongs to the caller
        public void Dispose()
        {
        }
    }
}

/// <summary>
/// A zero-allocation, stack-only enumerable yielding contiguous pages of fixed-size duplicate values
/// as <see cref="ReadOnlySpan{T}"/> for a key in an <see cref="DatabaseOpenFlags.DuplicatesFixed"/> database.
/// </summary>
#if NET5_0_OR_GREATER
[SkipLocalsInit]
#endif
public readonly ref struct CursorFixedValuePagesEnumerable<T> where T : unmanaged
{
    private readonly LightningCursor? _cursor;
    private readonly MDBValue _firstPage;
    private readonly bool _hasFirst;
    private readonly bool _hasMorePages;

    internal CursorFixedValuePagesEnumerable(LightningCursor cursor, MDBValue firstPage, bool hasMorePages)
    {
        _cursor = cursor;
        _firstPage = firstPage;
        _hasFirst = !firstPage.IsEmpty;
        _hasMorePages = hasMorePages;
    }

    public Enumerator GetEnumerator() => new(_cursor, _firstPage, _hasFirst, _hasMorePages);

    public ref struct Enumerator
    {
        private readonly LightningCursor? _cursor;
        private readonly MDBValue _firstPage;
        private bool _hasFirst;
        private bool _hasMorePages;
        private ReadOnlySpan<T> _current;

        internal Enumerator(LightningCursor? cursor, MDBValue firstPage, bool hasFirst, bool hasMorePages)
        {
            _cursor = cursor;
            _firstPage = firstPage;
            _hasFirst = hasFirst;
            _hasMorePages = hasMorePages;
            _current = default;
        }

        public bool MoveNext()
        {
            if (_hasFirst)
            {
                _hasFirst = false;
                _current = LightningCursor.CastFixedValues<T>(_firstPage.AsSpan());
                return true;
            }

            if (!_hasMorePages || _cursor is null)
                return false;

            var resultCode = _cursor.NextMultiple<T>(out var page);
            if (resultCode == MDBResultCode.Success)
            {
                if (page.IsEmpty)
                {
                    _hasMorePages = false;
                    return false;
                }

                _current = page;
                return true;
            }

            _hasMorePages = false;
            resultCode.ThrowOnReadError();
            return false;
        }

        public ReadOnlySpan<T> Current => _current;
    }
}

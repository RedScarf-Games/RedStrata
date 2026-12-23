using System;

namespace RedStrata.Core.Collections;

/// <summary>Growable double-ended queue backed by a power-of-two array. Not thread-safe.</summary>
public sealed class RingBuffer<T>
{
    private T[] _items;
    private int _head;
    private int _count;

    public RingBuffer(int capacity = 16) => _items = new T[Mathematics.MathX.NextPowerOfTwo(Math.Max(2, capacity))];

    public int Count => _count;
    public bool IsEmpty => _count == 0;

    public T this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(index));
            return _items[(_head + index) & (_items.Length - 1)];
        }
        set
        {
            if ((uint)index >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(index));
            _items[(_head + index) & (_items.Length - 1)] = value;
        }
    }

    public void PushBack(T item)
    {
        if (_count == _items.Length) Grow();
        _items[(_head + _count) & (_items.Length - 1)] = item;
        _count++;
    }

    public void PushFront(T item)
    {
        if (_count == _items.Length) Grow();
        _head = (_head - 1) & (_items.Length - 1);
        _items[_head] = item;
        _count++;
    }

    public T PopFront()
    {
        if (_count == 0) throw new InvalidOperationException("Ring buffer is empty.");
        T item = _items[_head];
        _items[_head] = default!;
        _head = (_head + 1) & (_items.Length - 1);
        _count--;
        return item;
    }

    public T PopBack()
    {
        if (_count == 0) throw new InvalidOperationException("Ring buffer is empty.");
        int i = (_head + _count - 1) & (_items.Length - 1);
        T item = _items[i];
        _items[i] = default!;
        _count--;
        return item;
    }

    public T PeekFront() => _count == 0 ? throw new InvalidOperationException("Ring buffer is empty.") : _items[_head];

    public void Clear()
    {
        Array.Clear(_items);
        _head = 0;
        _count = 0;
    }

    private void Grow()
    {
        var next = new T[_items.Length * 2];
        for (int i = 0; i < _count; i++) next[i] = _items[(_head + i) & (_items.Length - 1)];
        _items = next;
        _head = 0;
    }
}

using System;

namespace RedStrata.Lighting;

/// <summary>Light storage of one 16x16 column. A null section is uniform with the value in <see cref="Uniform"/>.</summary>
internal sealed class ColumnLight
{
    public ColumnLight(int sectionCount)
    {
        Sections = new byte[sectionCount][];
        Uniform = new byte[sectionCount];
        Dirty = new bool[sectionCount];
    }

    public readonly byte[]?[] Sections;
    public readonly byte[] Uniform;
    public readonly bool[] Dirty;
    /// <summary>Solved in isolation: light may be written into this column.</summary>
    public bool Active;
    public bool Lit;
    /// <summary>Its light is requested and not solved in isolation yet: it is in the pending list or has a <see cref="Slot"/>.</summary>
    public bool Queued;
    /// <summary>Where it is being solved in isolation.</summary>
    public LightSlot? Slot;
    /// <summary>A job failed with it, so the owner thread solves it.</summary>
    public bool JobFailed;
    public bool NeedReset;
    /// <summary>Being re-solved after an overflow: further overflows drop entries instead of re-solving forever. Cleared when the re-solve finishes.</summary>
    public bool Degraded;

    /// <summary>Makes it like a new one. The sections must be null already.</summary>
    public void Reset()
    {
        Array.Clear(Uniform);
        Array.Clear(Dirty);
        Slot = null;
        Active = Lit = Queued = JobFailed = NeedReset = Degraded = false;
    }
}

/// <summary>Fixed-capacity ring of (x, y, z, value) entries stored in one int array.</summary>
internal sealed class EntryRing
{
    private readonly int[] _data;
    private readonly int _capacity;
    private int _head;
    private int _count;

    public EntryRing(int capacity)
    {
        _capacity = capacity;
        _data = new int[capacity * 4];
    }

    public int Count => _count;

    public bool Enqueue(int x, int y, int z, int v)
    {
        if (_count == _capacity)
        {
            return false;
        }

        int tail = _head + _count;
        if (tail >= _capacity)
        {
            tail -= _capacity;
        }

        int i = tail * 4;
        _data[i] = x;
        _data[i + 1] = y;
        _data[i + 2] = z;
        _data[i + 3] = v;
        _count++;
        return true;
    }

    public void Dequeue(out int x, out int y, out int z, out int v)
    {
        int i = _head * 4;
        x = _data[i];
        y = _data[i + 1];
        z = _data[i + 2];
        v = _data[i + 3];
        _head++;
        if (_head == _capacity)
        {
            _head = 0;
        }

        _count--;
    }

    public void Clear()
    {
        _head = 0;
        _count = 0;
    }
}

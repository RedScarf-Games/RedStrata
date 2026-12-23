using System.Threading;

namespace RedStrata.Core.Jobs;

/// <summary>
/// Growable Chase-Lev work-stealing deque. Only the owning worker calls <see cref="Push"/>, <see cref="Pop"/> (LIFO) <see cref="PeekNewest"/>, <see cref="PeekOldest"/> and
/// <see cref="TryDrop"/>;
/// any thread may call <see cref="Steal"/> (FIFO).
/// </summary>
internal sealed class WorkDeque
{
    private const int InitialCapacity = 32;

    private object?[] _items = new object?[InitialCapacity];
    private long _top;
    private long _bottom;

    public int Count
    {
        get
        {
            long top = Volatile.Read(ref _top);
            long count = Volatile.Read(ref _bottom) - top;
            return count > 0 ? (int)count : 0;
        }
    }

    public void Push(object item)
    {
        long bottom = _bottom;
        long top = Volatile.Read(ref _top);
        object?[] items = _items;
        if (bottom - top >= items.Length)
        {
            items = Grow(items, top, bottom);
        }

        items[bottom & (items.Length - 1)] = item;

        // Release: a thief that sees the new bottom also sees the item (and the grown array).
        Volatile.Write(ref _bottom, bottom + 1);
    }

    /// <summary>The item <see cref="Pop"/> would return, unless a thief takes it first.</summary>
    public object? PeekNewest()
    {
        long bottom = _bottom;
        return bottom > Volatile.Read(ref _top) ? _items[(bottom - 1) & (_items.Length - 1)] : null;
    }

    /// <summary>Owner only: the item a thief would take next, and its position for <see cref="TryDrop"/>.</summary>
    public object? PeekOldest(out long position)
    {
        position = Volatile.Read(ref _top);
        return _bottom > position ? _items[position & (_items.Length - 1)] : null;
    }

    /// <summary>Owner only: removes the oldest item if it is still the one at <paramref name="position"/>.</summary>
    public void TryDrop(long position)
    {
        if (Interlocked.CompareExchange(ref _top, position + 1, position) == position)
        {
            // Only the owner writes slots, so nothing new can be here. A late thief may read null and then loses on top.
            _items[position & (_items.Length - 1)] = null;
        }
    }

    public object? Pop()
    {
        long bottom = _bottom - 1;
        object?[] items = _items;
        Volatile.Write(ref _bottom, bottom);

        // The store of bottom must be visible before top is read. This store-then-load order is not given by acquire/release on
        // either x64 or ARM64; without the full fence the owner and a thief could both take the last item. The stress tests
        // catch its removal only by chance: the claim keeps a job from running twice, and what shows is a later push getting
        // lost. Do not remove the fence on the strength of a green run.
        Interlocked.MemoryBarrier();

        long top = Volatile.Read(ref _top);
        if (top > bottom)
        {
            Volatile.Write(ref _bottom, bottom + 1);
            return null;
        }

        long slot = bottom & (items.Length - 1);
        object? item = items[slot];
        if (top == bottom)
        {
            // Last item: race the thieves for it through top. In this scheduler a lost race would hide behind the claim of the
            // job, so no test fails without the compare; it keeps the deque's own promise of one taker per item.
            if (Interlocked.CompareExchange(ref _top, top + 1, top) != top)
            {
                item = null;
            }

            Volatile.Write(ref _bottom, bottom + 1);
        }

        if (item is not null)
        {
            items[slot] = null;
        }

        return item;
    }

    /// <summary>Takes the oldest item. <paramref name="contended"/> is set when the deque had items but another thread won.</summary>
    public object? Steal(out bool contended)
    {
        contended = false;
        long top = Volatile.Read(ref _top);

        // Pairs with the fence in Pop: top is read before bottom, in the single total order of the two fences. It is conservative,
        // not strictly needed on x64 and ARMv8 as far as review shows, and no test fails without it. Kept on purpose.
        Interlocked.MemoryBarrier();

        long bottom = Volatile.Read(ref _bottom);
        if (top >= bottom)
        {
            return null;
        }

        // Acquire on bottom above makes the array and the slot written before it visible.
        object?[] items = Volatile.Read(ref _items);
        object? item = Volatile.Read(ref items[top & (items.Length - 1)]);
        if (Interlocked.CompareExchange(ref _top, top + 1, top) != top)
        {
            contended = true;
            return null;
        }

        return item;
    }

    private object?[] Grow(object?[] items, long top, long bottom)
    {
        var grown = new object?[items.Length * 2];
        for (long i = top; i < bottom; i++)
        {
            grown[i & (grown.Length - 1)] = items[i & (items.Length - 1)];
        }

        // Thieves may still read the old array; it is never written again, so the values they read stay correct.
        Volatile.Write(ref _items, grown);
        return grown;
    }
}

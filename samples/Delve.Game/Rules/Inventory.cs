using System;

namespace Delve.Game;

/// <summary>A stack of items. Durability is -1 for non-tools.</summary>
public readonly record struct ItemStack(ItemId Item, int Count, int Durability)
{
    /// <summary>True when there is nothing in the stack.</summary>
    public bool IsEmpty => Count <= 0 || Item.IsNone;
}

/// <summary>Player inventory: 9 hotbar slots followed by 27 backpack slots.</summary>
public sealed class Inventory
{
    /// <summary>Hotbar slot count.</summary>
    public const int HotbarSize = 9;
    /// <summary>Backpack slot count.</summary>
    public const int BackpackSize = 27;
    /// <summary>Total slots.</summary>
    public const int Size = 36;

    private readonly DelveContent _content;
    private readonly ItemStack[] _slots = new ItemStack[Size];

    /// <summary>Creates an empty inventory.</summary>
    public Inventory(DelveContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        _content = content;
    }

    /// <summary>Reads a slot.</summary>
    public ItemStack this[int slot]
    {
        get
        {
            CheckSlot(slot);
            return _slots[slot];
        }
    }

    /// <summary>Overwrites a slot; empty stacks are normalised to default.</summary>
    public void Set(int slot, ItemStack s)
    {
        CheckSlot(slot);
        _slots[slot] = s.IsEmpty ? default : s;
    }

    /// <summary>Adds items, merging into existing stacks first (hotbar first), then empty slots. Returns the count that did not fit.</summary>
    public int Add(ItemId item, int count, int durability = -1)
    {
        if (item.IsNone || count <= 0)
        {
            return 0;
        }
        ItemDef def = _content.Item(item);
        int tool = def.Kind == ItemKind.Tool ? (durability < 0 ? def.Durability : durability) : -1;
        for (int i = 0; i < Size && count > 0; i++)
        {
            ItemStack s = _slots[i];
            if (!s.IsEmpty && s.Item == item && s.Count < def.MaxStack && def.MaxStack > 1)
            {
                int add = Math.Min(count, def.MaxStack - s.Count);
                _slots[i] = s with { Count = s.Count + add };
                count -= add;
            }
        }
        for (int i = 0; i < Size && count > 0; i++)
        {
            if (_slots[i].IsEmpty)
            {
                int add = Math.Min(count, def.MaxStack);
                _slots[i] = new ItemStack(item, add, tool);
                count -= add;
            }
        }
        return count;
    }

    /// <summary>Total count of an item across all slots.</summary>
    public int CountOf(ItemId item)
    {
        int total = 0;
        for (int i = 0; i < Size; i++)
        {
            if (!_slots[i].IsEmpty && _slots[i].Item == item)
            {
                total += _slots[i].Count;
            }
        }
        return total;
    }

    /// <summary>Removes exactly <paramref name="count"/> items (from the back, backpack first) or nothing.</summary>
    public bool TryRemove(ItemId item, int count)
    {
        if (count <= 0)
        {
            return true;
        }
        if (CountOf(item) < count)
        {
            return false;
        }
        for (int i = Size - 1; i >= 0 && count > 0; i--)
        {
            ItemStack s = _slots[i];
            if (s.IsEmpty || s.Item != item)
            {
                continue;
            }
            int take = Math.Min(count, s.Count);
            count -= take;
            _slots[i] = s.Count - take <= 0 ? default : s with { Count = s.Count - take };
        }
        return true;
    }

    /// <summary>Cursor interaction with a slot. Split: take half / place one.</summary>
    public void Click(int slot, ref ItemStack cursor, bool split)
    {
        CheckSlot(slot);
        ItemStack s = _slots[slot];
        if (cursor.IsEmpty)
        {
            cursor = default;
            if (s.IsEmpty)
            {
                return;
            }
            if (split && s.Count > 1)
            {
                int take = (s.Count + 1) / 2;
                cursor = s with { Count = take };
                _slots[slot] = s with { Count = s.Count - take };
            }
            else
            {
                cursor = s;
                _slots[slot] = default;
            }
            return;
        }
        if (s.IsEmpty)
        {
            int put = split ? 1 : cursor.Count;
            _slots[slot] = cursor with { Count = put };
            cursor = cursor.Count - put <= 0 ? default : cursor with { Count = cursor.Count - put };
            return;
        }
        int max = _content.Item(s.Item).MaxStack;
        if (s.Item == cursor.Item && max > 1)
        {
            int room = max - s.Count;
            int move = Math.Min(split ? 1 : cursor.Count, room);
            if (move > 0)
            {
                _slots[slot] = s with { Count = s.Count + move };
                cursor = cursor.Count - move <= 0 ? default : cursor with { Count = cursor.Count - move };
            }
            return;
        }
        _slots[slot] = cursor;
        cursor = s;
    }

    /// <summary>Wears a tool down. Clears the slot and returns true when it breaks.</summary>
    public bool DamageTool(int slot, int amount)
    {
        CheckSlot(slot);
        ItemStack s = _slots[slot];
        if (s.IsEmpty || _content.Item(s.Item).Kind != ItemKind.Tool)
        {
            return false;
        }
        int d = s.Durability - amount;
        if (d <= 0)
        {
            _slots[slot] = default;
            return true;
        }
        _slots[slot] = s with { Durability = d };
        return false;
    }

    /// <summary>Empties all slots.</summary>
    public void Clear() => Array.Clear(_slots);

    private static void CheckSlot(int slot)
    {
        if ((uint)slot >= Size)
        {
            throw new ArgumentOutOfRangeException(nameof(slot));
        }
    }
}

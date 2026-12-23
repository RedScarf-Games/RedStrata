using System;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;

namespace Delve.Game;

/// <summary>Receives an item stack dropped at a cell (for example when a furnace is broken).</summary>
public delegate void DropSink(in ItemStack stack, Int3 cell);

/// <summary>State and simulation of all furnaces in a world. Single owner thread.</summary>
public sealed class FurnaceSystem
{
    /// <summary>Maximum number of furnaces.</summary>
    public const int Capacity = 256;
    /// <summary>Input slot index for <see cref="Click"/>.</summary>
    public const int InputSlot = 0;
    /// <summary>Fuel slot index for <see cref="Click"/>.</summary>
    public const int FuelSlot = 1;
    /// <summary>Output slot index for <see cref="Click"/>.</summary>
    public const int OutputSlot = 2;

    private sealed class Furnace
    {
        public Int3 Cell;
        public ItemStack Input;
        public ItemStack Fuel;
        public ItemStack Output;
        public int BurnLeft;
        public int BurnMax;
        public int Progress;
    }

    private readonly DelveContent _content;
    private readonly Furnace[] _furnaces = new Furnace[Capacity];
    private int _count;

    /// <summary>Creates an empty system.</summary>
    public FurnaceSystem(DelveContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        _content = content;
    }

    /// <summary>Number of furnaces with state.</summary>
    public int Count => _count;

    /// <summary>Creates state for the cell if missing. Returns false when the system is full.</summary>
    public bool TryOpen(Int3 cell)
    {
        if (Find(cell) >= 0)
        {
            return true;
        }
        if (_count >= Capacity)
        {
            return false;
        }
        _furnaces[_count++] = new Furnace { Cell = cell };
        return true;
    }

    /// <summary>Returns a snapshot of the furnace at the cell, if any.</summary>
    public bool Get(Int3 cell, out FurnaceView view)
    {
        int i = Find(cell);
        if (i < 0)
        {
            view = default;
            return false;
        }
        view = ToView(_furnaces[i]);
        return true;
    }

    /// <summary>Returns a snapshot of the furnace at the cell, or a default view when none exists.</summary>
    public FurnaceView Get(Int3 cell)
    {
        Get(cell, out FurnaceView view);
        return view;
    }

    /// <summary>Cursor interaction with a furnace slot (0 input, 1 fuel, 2 output; output is take-only).</summary>
    public void Click(Int3 cell, int slot, ref ItemStack cursor)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(slot, OutputSlot);
        int index = Find(cell);
        if (index < 0)
        {
            return;
        }
        Furnace f = _furnaces[index];
        ref ItemStack target = ref (slot == InputSlot ? ref f.Input : ref (slot == FuelSlot ? ref f.Fuel : ref f.Output));
        if (cursor.IsEmpty)
        {
            cursor = target;
            target = default;
            return;
        }
        if (slot == OutputSlot)
        {
            if (!target.IsEmpty && target.Item == cursor.Item)
            {
                int room = _content.Item(target.Item).MaxStack - cursor.Count;
                int move = Math.Min(room, target.Count);
                if (move > 0)
                {
                    cursor = cursor with { Count = cursor.Count + move };
                    target = target.Count - move <= 0 ? default : target with { Count = target.Count - move };
                }
            }
            return;
        }
        if (!Accepts(slot, cursor.Item))
        {
            return;
        }
        if (target.IsEmpty)
        {
            target = cursor;
            cursor = default;
            return;
        }
        int max = _content.Item(target.Item).MaxStack;
        if (target.Item == cursor.Item && max > 1)
        {
            int move = Math.Min(cursor.Count, max - target.Count);
            if (move > 0)
            {
                target = target with { Count = target.Count + move };
                cursor = cursor.Count - move <= 0 ? default : cursor with { Count = cursor.Count - move };
            }
            return;
        }
        (target, cursor) = (cursor, target);
    }

    /// <summary>Advances all furnaces by <paramref name="ticks"/> game ticks.</summary>
    public void Step(int ticks, GameEventQueue events)
    {
        ArgumentNullException.ThrowIfNull(events);
        for (int i = 0; i < _count; i++)
        {
            Furnace f = _furnaces[i];
            for (int t = 0; t < ticks; t++)
            {
                StepOne(f, events);
            }
        }
    }

    /// <summary>Removes the furnace at the cell and emits all its contents to the sink.</summary>
    public void Remove(Int3 cell, DropSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        int index = Find(cell);
        if (index < 0)
        {
            return;
        }
        Furnace f = _furnaces[index];
        _furnaces[index] = _furnaces[_count - 1];
        _furnaces[--_count] = null!;
        if (!f.Input.IsEmpty)
        {
            sink(in f.Input, cell);
        }
        if (!f.Fuel.IsEmpty)
        {
            sink(in f.Fuel, cell);
        }
        if (!f.Output.IsEmpty)
        {
            sink(in f.Output, cell);
        }
    }

    /// <summary>Serialises all furnaces.</summary>
    public void Write(ByteWriter w)
    {
        ArgumentNullException.ThrowIfNull(w);
        w.WriteU16((ushort)_count);
        for (int i = 0; i < _count; i++)
        {
            Furnace f = _furnaces[i];
            w.WriteI32(f.Cell.X);
            w.WriteI32(f.Cell.Y);
            w.WriteI32(f.Cell.Z);
            WriteStack(w, f.Input);
            WriteStack(w, f.Fuel);
            WriteStack(w, f.Output);
            w.WriteI32(f.BurnLeft);
            w.WriteI32(f.BurnMax);
            w.WriteI32(f.Progress);
        }
    }

    /// <summary>Replaces all furnaces with data from the reader. Throws <see cref="WireFormatException"/> on malformed data.</summary>
    public void Read(ref ByteReader r)
    {
        int count = r.ReadU16();
        if (count > Capacity)
        {
            throw new WireFormatException("Furnace count out of range: " + count);
        }
        var loaded = new Furnace[count];
        int n = 0;
        for (int i = 0; i < count; i++)
        {
            var f = new Furnace
            {
                Cell = new Int3(r.ReadI32(), r.ReadI32(), r.ReadI32()),
            };
            f.Input = ReadStack(ref r);
            f.Fuel = ReadStack(ref r);
            f.Output = ReadStack(ref r);
            f.BurnLeft = Math.Max(0, r.ReadI32());
            f.BurnMax = Math.Max(f.BurnLeft, Math.Max(0, r.ReadI32()));
            f.Progress = Math.Max(0, r.ReadI32());
            bool duplicate = false;
            for (int j = 0; j < n; j++)
            {
                if (loaded[j].Cell.Equals(f.Cell))
                {
                    duplicate = true;
                    break;
                }
            }
            if (!duplicate)
            {
                loaded[n++] = f;
            }
        }
        Array.Clear(_furnaces);
        Array.Copy(loaded, _furnaces, n);
        _count = n;
    }

    /// <summary>Removes all furnace state.</summary>
    public void Clear()
    {
        Array.Clear(_furnaces);
        _count = 0;
    }

    /// <summary>Replaces all furnace state with a copy of another system's state.</summary>
    public void CopyFrom(FurnaceSystem other)
    {
        ArgumentNullException.ThrowIfNull(other);
        Array.Clear(_furnaces);
        Array.Copy(other._furnaces, _furnaces, other._count);
        _count = other._count;
    }

    private bool Accepts(int slot, ItemId item)
    {
        if (!_content.HasItem(item))
        {
            return false;
        }
        return slot == InputSlot ? DelveRecipes.TryGetSmelt(item, out _) : _content.Item(item).FuelTicks > 0;
    }

    private void StepOne(Furnace f, GameEventQueue events)
    {
        bool canSmelt = TrySmelt(f, out SmeltRecipe recipe);
        if (f.BurnLeft == 0 && canSmelt && !f.Fuel.IsEmpty)
        {
            int fuelTicks = _content.Item(f.Fuel.Item).FuelTicks;
            if (fuelTicks > 0)
            {
                f.BurnLeft = fuelTicks;
                f.BurnMax = fuelTicks;
                f.Fuel = f.Fuel.Count <= 1 ? default : f.Fuel with { Count = f.Fuel.Count - 1 };
                events.Push(new GameEvent(GameEventKind.Sound, GameSound.FurnaceLit,
                    new Double3(f.Cell.X + 0.5, f.Cell.Y + 0.5, f.Cell.Z + 0.5), 0, 0, null));
            }
        }
        if (f.BurnLeft > 0)
        {
            f.BurnLeft--;
            if (canSmelt)
            {
                f.Progress++;
                if (f.Progress >= recipe.Ticks)
                {
                    f.Progress = 0;
                    f.Input = f.Input.Count <= 1 ? default : f.Input with { Count = f.Input.Count - 1 };
                    f.Output = f.Output.IsEmpty
                        ? new ItemStack(recipe.Output, 1, -1)
                        : f.Output with { Count = f.Output.Count + 1 };
                }
            }
            else
            {
                f.Progress = 0;
            }
            if (f.BurnLeft == 0)
            {
                f.BurnMax = 0;
            }
        }
        else
        {
            f.Progress = 0;
        }
    }

    private bool TrySmelt(Furnace f, out SmeltRecipe recipe)
    {
        recipe = default;
        if (f.Input.IsEmpty || !DelveRecipes.TryGetSmelt(f.Input.Item, out recipe))
        {
            return false;
        }
        if (f.Output.IsEmpty)
        {
            return true;
        }
        return f.Output.Item == recipe.Output && f.Output.Count < _content.Item(f.Output.Item).MaxStack;
    }

    private FurnaceView ToView(Furnace f)
    {
        double progress = 0;
        if (!f.Input.IsEmpty && DelveRecipes.TryGetSmelt(f.Input.Item, out SmeltRecipe recipe) && recipe.Ticks > 0)
        {
            progress = Math.Min(1.0, (double)f.Progress / recipe.Ticks);
        }
        double burn = f.BurnMax > 0 ? Math.Min(1.0, (double)f.BurnLeft / f.BurnMax) : 0.0;
        return new FurnaceView(f.Cell, f.Input, f.Fuel, f.Output, burn, progress);
    }

    private int Find(Int3 cell)
    {
        for (int i = 0; i < _count; i++)
        {
            if (_furnaces[i].Cell.Equals(cell))
            {
                return i;
            }
        }
        return -1;
    }

    private static void WriteStack(ByteWriter w, ItemStack s)
    {
        if (s.IsEmpty)
        {
            w.WriteU16(0);
            w.WriteU8(0);
            w.WriteU16(0);
            return;
        }
        w.WriteU16(s.Item.Value);
        w.WriteU8((byte)Math.Clamp(s.Count, 0, 255));
        w.WriteU16(s.Durability < 0 ? (ushort)0xFFFF : (ushort)Math.Min(s.Durability, 0xFFFE));
    }

    private ItemStack ReadStack(ref ByteReader r)
    {
        ushort item = r.ReadU16();
        int count = r.ReadU8();
        ushort dur = r.ReadU16();
        var id = new ItemId(item);
        if (item == 0 || count == 0 || !_content.HasItem(id))
        {
            return default;
        }
        count = Math.Min(count, _content.Item(id).MaxStack);
        ItemDef def = _content.Item(id);
        int durability = def.Kind == ItemKind.Tool ? Math.Clamp((int)dur == 0xFFFF ? def.Durability : dur, 1, def.Durability) : -1;
        return new ItemStack(id, count, durability);
    }
}

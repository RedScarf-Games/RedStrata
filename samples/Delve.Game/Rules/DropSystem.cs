using System;
using RedStrata.Core.Mathematics;
using RedStrata.Physics.Character;

namespace Delve.Game;

/// <summary>Dropped item entities: fixed pool, gravity, merging, pickup and despawn. Single owner thread.</summary>
public sealed class DropSystem
{
    /// <summary>Seconds before a drop can be picked up.</summary>
    public const double PickupDelay = 0.5;

    /// <summary>Pickup radius around the player centre, metres.</summary>
    public const double PickupRadius = 1.5;

    /// <summary>Seconds until an untouched drop despawns.</summary>
    public const double Lifetime = 300.0;

    /// <summary>Drops closer than this merge when they hold the same item.</summary>
    public const double MergeRadius = 0.5;

    /// <summary>Largest merged stack.</summary>
    public const int MaxMergedCount = 64;

    private static readonly BodySettings Body = new(HalfWidth: 0.125, Height: 0.25)
    {
        Gravity = 28, StepHeight = 0, GroundFriction = 8, FluidDrag = 3, FloatSpeed = 2.0 / 3.0,
    };

    private const double MergeInterval = 0.25;
    private const double PlayerCentreHeight = 0.9;
    /// <summary>Drops are always bright, so that they are found in the dark.</summary>
    private const byte FullLight = 0xF0;

    private struct Drop
    {
        public int Id;
        public ItemStack Stack;
        public BodyState Body;
        public double Age;
        public bool PlayerOwned;
    }

    private readonly Drop[] _drops;
    private int _count;
    private int _nextId = 1;
    private double _mergeTimer;
    private IMobTerrain? _terrain;
    private BodyMover _mover = null!; // made in the first step

    /// <summary>Creates a pool of the given capacity.</summary>
    public DropSystem(int capacity = 512)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _drops = new Drop[capacity];
    }

    /// <summary>Live drop count.</summary>
    public int Count => _count;

    /// <summary>Adds a drop. When the pool is full it merges into the nearest same-item drop, else replaces the oldest world drop (player and death drops last).</summary>
    public void Spawn(ItemStack stack, Double3 pos, Double3 vel, bool playerOwned = false)
    {
        if (stack.IsEmpty)
        {
            return;
        }
        int slot;
        if (_count < _drops.Length)
        {
            slot = _count++;
        }
        else
        {
            slot = FindMergeTarget(stack, pos);
            if (slot >= 0)
            {
                _drops[slot].Stack = _drops[slot].Stack with { Count = _drops[slot].Stack.Count + stack.Count };
                _drops[slot].PlayerOwned |= playerOwned;
                return;
            }
            slot = -1;
            for (int i = 0; i < _count; i++)
            {
                if (_drops[i].PlayerOwned)
                {
                    continue;
                }
                if (slot < 0 || _drops[i].Age > _drops[slot].Age)
                {
                    slot = i;
                }
            }
            if (slot < 0)
            {
                slot = 0;
                for (int i = 1; i < _count; i++)
                {
                    if (_drops[i].Age > _drops[slot].Age)
                    {
                        slot = i;
                    }
                }
            }
        }
        _drops[slot] = new Drop { Id = _nextId++, Stack = stack, Body = new BodyState { Feet = pos, Velocity = vel }, Age = 0, PlayerOwned = playerOwned };
    }

    private int FindMergeTarget(ItemStack stack, Double3 pos)
    {
        int best = -1;
        double bestD = double.MaxValue;
        for (int i = 0; i < _count; i++)
        {
            if (_drops[i].Stack.Item != stack.Item || _drops[i].Stack.Durability != stack.Durability
                || _drops[i].Stack.Count + stack.Count > MaxMergedCount)
            {
                continue;
            }
            Double3 d = _drops[i].Body.Feet - pos;
            double dist = d.LengthSquared;
            if (dist < bestD)
            {
                bestD = dist;
                best = i;
            }
        }
        return best;
    }

    /// <summary>Steps the drops.</summary>
    public void Step(IMobTerrain terrain, double dt, Double3 playerFeet, Inventory inventory, GameEventQueue events)
    {
        Double3 centre = playerFeet + new Double3(0, PlayerCentreHeight, 0);
        if (!ReferenceEquals(_terrain, terrain))
        {
            _terrain = terrain;
            _mover = terrain.CreateMover(Body);
        }

        for (int i = 0; i < _count; i++)
        {
            ref Drop d = ref _drops[i];
            d.Age += dt;
            if (d.Age >= Lifetime)
            {
                Remove(i--);
                continue;
            }

            _mover.Step(ref d.Body, dt);

            if (d.Age >= PickupDelay && (d.Body.Feet - centre).LengthSquared <= PickupRadius * PickupRadius)
            {
                int total = d.Stack.Count;
                int left = inventory.Add(d.Stack.Item, total, d.Stack.Durability);
                int picked = total - left;
                if (picked > 0)
                {
                    events.Push(new GameEvent(GameEventKind.Sound, GameSound.Pickup, d.Body.Feet, 0, 0, null));
                    events.Push(new GameEvent(GameEventKind.ItemPicked, GameSound.None, d.Body.Feet, d.Stack.Item.Value, picked, null));
                }
                if (left <= 0)
                {
                    Remove(i--);
                    continue;
                }
                d.Stack = d.Stack with { Count = left };
            }
        }

        _mergeTimer += dt;
        if (_mergeTimer >= MergeInterval)
        {
            _mergeTimer = 0;
            MergeNearby();
        }
    }

    private void MergeNearby()
    {
        double r2 = MergeRadius * MergeRadius;
        for (int i = 0; i < _count; i++)
        {
            for (int j = i + 1; j < _count; j++)
            {
                if (_drops[i].Stack.Item != _drops[j].Stack.Item || _drops[i].Stack.Durability != _drops[j].Stack.Durability)
                {
                    continue;
                }
                if ((_drops[i].Body.Feet - _drops[j].Body.Feet).LengthSquared > r2)
                {
                    continue;
                }
                int sum = _drops[i].Stack.Count + _drops[j].Stack.Count;
                if (sum > MaxMergedCount)
                {
                    continue;
                }
                _drops[i].Stack = _drops[i].Stack with { Count = sum };
                _drops[i].Age = Math.Min(_drops[i].Age, _drops[j].Age);
                Remove(j--);
            }
        }
    }

    private void Remove(int index)
    {
        _count--;
        _drops[index] = _drops[_count];
        _drops[_count] = default;
    }

    /// <summary>Copies drop views; returns the number written (at most the span length).</summary>
    public int CopyViews(Span<DropView> output)
    {
        int n = Math.Min(output.Length, _count);
        for (int i = 0; i < n; i++)
        {
            ref Drop d = ref _drops[i];
            output[i] = new DropView(d.Id, d.Stack.Item, d.Body.Feet, d.Age * 2.0, FullLight);
        }
        return n;
    }

    /// <summary>Stack of the drop at an index (for tests and saving).</summary>
    public ItemStack StackAt(int index) => _drops[index].Stack;

    /// <summary>Removes all drops.</summary>
    public void Clear()
    {
        Array.Clear(_drops, 0, _count);
        _count = 0;
        _mergeTimer = 0;
    }
}

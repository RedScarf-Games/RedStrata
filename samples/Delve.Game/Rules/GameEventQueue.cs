using System;
using RedStrata.Core.Mathematics;

namespace Delve.Game;

/// <summary>A gameplay event for the client (sound, toast, state change). Text is always a cached constant.</summary>
public readonly record struct GameEvent(GameEventKind Kind, GameSound Sound, Double3 Position, int A, int B, string? Text);

/// <summary>Fixed-capacity FIFO of game events. A full queue drops the oldest event. Single owner thread.</summary>
public sealed class GameEventQueue
{
    private readonly GameEvent[] _items;
    private int _head;
    private int _count;

    /// <summary>Creates a queue holding up to <paramref name="capacity"/> events.</summary>
    public GameEventQueue(int capacity = 256)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _items = new GameEvent[capacity];
    }

    /// <summary>Number of queued events.</summary>
    public int Count => _count;

    /// <summary>Enqueues an event, dropping the oldest when full.</summary>
    public void Push(in GameEvent e)
    {
        if (_count == _items.Length)
        {
            _head = (_head + 1) % _items.Length;
            _count--;
        }
        _items[(_head + _count) % _items.Length] = e;
        _count++;
    }

    /// <summary>Dequeues the oldest event.</summary>
    public bool TryPop(out GameEvent e)
    {
        if (_count == 0)
        {
            e = default;
            return false;
        }
        e = _items[_head];
        _head = (_head + 1) % _items.Length;
        _count--;
        return true;
    }
}

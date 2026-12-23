using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace RedStrata.Simulation;

/// <summary>
/// Typed, double-buffered event stream. Events published during tick N are readable through
/// <see cref="Current{T}"/> during tick N and through <see cref="Previous{T}"/> during tick N+1,
/// then discarded. Channels are created on first publish and reused, so steady-state publishing
/// does not allocate. Publishing is thread-safe; cross-thread order is only deterministic when
/// the scheduler serialises publishers (declare the event type in <c>Writes</c>).
/// </summary>
public sealed class EventBus
{
    private readonly object _sync = new();
    private readonly Dictionary<Type, EventChannelBase> _byType = new();
    private readonly List<EventChannelBase> _channels = new();

    /// <summary>Publishes an event into the current tick's buffer.</summary>
    public void Publish<T>(in T value) where T : struct
    {
        lock (_sync)
        {
            Channel<T> channel = GetOrCreate<T>();
            channel.Current.Add(value);
        }
    }

    /// <summary>Events published earlier in the current tick.</summary>
    public ReadOnlySpan<T> Current<T>() where T : struct
    {
        lock (_sync)
        {
            return TryGet<T>() is { } channel ? CollectionsMarshal.AsSpan(channel.Current) : ReadOnlySpan<T>.Empty;
        }
    }

    /// <summary>Events published during the previous tick.</summary>
    public ReadOnlySpan<T> Previous<T>() where T : struct
    {
        lock (_sync)
        {
            return TryGet<T>() is { } channel ? CollectionsMarshal.AsSpan(channel.Previous) : ReadOnlySpan<T>.Empty;
        }
    }

    /// <summary>
    /// Ends a tick: discards events older than the previous tick and makes the current buffer
    /// the previous one. Called by the host at the start of every tick.
    /// </summary>
    public void AdvanceTick()
    {
        lock (_sync)
        {
            for (int i = 0; i < _channels.Count; i++)
            {
                _channels[i].Advance();
            }
        }
    }

    private Channel<T>? TryGet<T>() where T : struct
    {
        return _byType.TryGetValue(typeof(T), out EventChannelBase? found) ? (Channel<T>)found : null;
    }

    private Channel<T> GetOrCreate<T>() where T : struct
    {
        Channel<T>? existing = TryGet<T>();
        if (existing is not null)
        {
            return existing;
        }
        var created = new Channel<T>();
        _byType.Add(typeof(T), created);
        _channels.Add(created);
        return created;
    }

    private abstract class EventChannelBase
    {
        public abstract void Advance();
    }

    private sealed class Channel<T> : EventChannelBase where T : struct
    {
        public List<T> Previous = new(16);
        public List<T> Current = new(16);

        public override void Advance()
        {
            Previous.Clear();
            (Previous, Current) = (Current, Previous);
        }
    }
}

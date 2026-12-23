using System;
using System.Collections.Generic;

namespace RedStrata.Simulation;

/// <summary>
/// Marker for player or AI requests that are validated before game systems see them.
/// Implementations must be unmanaged structs.
/// </summary>
public interface IIntent
{
}

/// <summary>
/// Validates an intent during drain. Returns <c>null</c> to accept, or a rejection reason.
/// Must not submit intents.
/// </summary>
public delegate string? IntentValidator<T>(in T intent) where T : unmanaged, IIntent;

/// <summary>Published on the event bus when an intent fails validation.</summary>
/// <param name="IntentType">Short type name of the intent.</param>
/// <param name="Tick">Tick the intent was submitted for.</param>
/// <param name="Source">Source id that submitted it.</param>
/// <param name="Sequence">Per-type submission sequence.</param>
/// <param name="Reason">Validator's rejection reason.</param>
public readonly record struct IntentRejected(
    string IntentType,
    ulong Tick,
    int Source,
    ulong Sequence,
    string Reason);

/// <summary>
/// Thread-safe intake for intents. <see cref="Submit{T}"/> may be called from any thread.
/// <see cref="Drain"/> runs at the start of the Input phase and makes intents due at or before the
/// given tick available through <see cref="Accepted{T}"/>, ordered by tick, then source id, then
/// sequence. Determinism across threads requires each thread to use a distinct source id.
/// </summary>
public sealed class IntentHub
{
    private readonly object _sync = new();
    private readonly Dictionary<Type, IntentQueueBase> _byType = new();
    private readonly List<IntentQueueBase> _queues = new();
    private readonly EventBus _events;

    /// <summary>Creates an intent hub that publishes rejections to <paramref name="events"/>.</summary>
    public IntentHub(EventBus events)
    {
        _events = events ?? throw new ArgumentNullException(nameof(events));
    }

    /// <summary>Registers intent type <typeparamref name="T"/> with an optional validator. Setup only.</summary>
    public void Register<T>(IntentValidator<T>? validate = null) where T : unmanaged, IIntent
    {
        lock (_sync)
        {
            if (_byType.ContainsKey(typeof(T)))
            {
                throw new InvalidOperationException($"Intent type {typeof(T).Name} is already registered.");
            }
            var queue = new IntentQueue<T>(validate);
            _byType.Add(typeof(T), queue);
            _queues.Add(queue);
        }
    }

    /// <summary>Queues an intent for <paramref name="tick"/>. Thread-safe.</summary>
    /// <exception cref="InvalidOperationException">The intent type was not registered.</exception>
    public void Submit<T>(in T intent, ulong tick, int source) where T : unmanaged, IIntent
    {
        lock (_sync)
        {
            if (!_byType.TryGetValue(typeof(T), out IntentQueueBase? found))
            {
                throw new InvalidOperationException($"Intent type {typeof(T).Name} is not registered.");
            }
            ((IntentQueue<T>)found).Enqueue(intent, tick, source);
        }
    }

    /// <summary>
    /// Moves intents due at or before <paramref name="now"/> through validation. Accepted intents
    /// become readable through <see cref="Accepted{T}"/> until the next drain.
    /// </summary>
    public void Drain(ulong now)
    {
        lock (_sync)
        {
            for (int i = 0; i < _queues.Count; i++)
            {
                _queues[i].Drain(now, _events);
            }
        }
    }

    /// <summary>Intents of type <typeparamref name="T"/> accepted by the last drain.</summary>
    public ReadOnlySpan<T> Accepted<T>() where T : unmanaged, IIntent
    {
        lock (_sync)
        {
            return _byType.TryGetValue(typeof(T), out IntentQueueBase? found)
                ? ((IntentQueue<T>)found).AcceptedSpan()
                : ReadOnlySpan<T>.Empty;
        }
    }

    /// <summary>
    /// Source id of each entry of <see cref="Accepted{T}"/>: same order and length, valid until the next drain.
    /// Rules use it to check reach, ownership and claims, which an <see cref="IntentValidator{T}"/> cannot see.
    /// </summary>
    public ReadOnlySpan<int> AcceptedSources<T>() where T : unmanaged, IIntent
    {
        lock (_sync)
        {
            return _byType.TryGetValue(typeof(T), out IntentQueueBase? found)
                ? ((IntentQueue<T>)found).AcceptedSourcesSpan()
                : ReadOnlySpan<int>.Empty;
        }
    }

    private abstract class IntentQueueBase
    {
        public abstract void Drain(ulong now, EventBus events);
    }

    private readonly record struct Entry<T>(ulong Tick, int Source, ulong Sequence, T Value)
        : IComparable<Entry<T>> where T : unmanaged
    {
        public int CompareTo(Entry<T> other)
        {
            int c = Tick.CompareTo(other.Tick);
            if (c != 0) return c;
            c = Source.CompareTo(other.Source);
            return c != 0 ? c : Sequence.CompareTo(other.Sequence);
        }
    }

    private sealed class IntentQueue<T> : IntentQueueBase where T : unmanaged, IIntent
    {
        private readonly IntentValidator<T>? _validate;
        private readonly List<Entry<T>> _pending = new(64);
        private readonly List<Entry<T>> _due = new(64);
        private readonly List<T> _accepted = new(64);
        private readonly List<int> _sources = new(64); // parallel to _accepted
        private ulong _sequence;

        public IntentQueue(IntentValidator<T>? validate)
        {
            _validate = validate;
        }

        public void Enqueue(in T intent, ulong tick, int source)
        {
            _pending.Add(new Entry<T>(tick, source, _sequence++, intent));
        }

        public ReadOnlySpan<T> AcceptedSpan() => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_accepted);

        public ReadOnlySpan<int> AcceptedSourcesSpan() => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_sources);

        public override void Drain(ulong now, EventBus events)
        {
            _accepted.Clear();
            _sources.Clear();
            if (_pending.Count == 0)
            {
                return;
            }

            _due.Clear();
            int keep = 0;
            for (int i = 0; i < _pending.Count; i++)
            {
                Entry<T> e = _pending[i];
                if (e.Tick <= now)
                {
                    _due.Add(e);
                }
                else
                {
                    _pending[keep++] = e;
                }
            }
            _pending.RemoveRange(keep, _pending.Count - keep);

            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_due).Sort();
            for (int i = 0; i < _due.Count; i++)
            {
                Entry<T> e = _due[i];
                string? reason = _validate is null ? null : _validate(e.Value);
                if (reason is null)
                {
                    _accepted.Add(e.Value);
                    _sources.Add(e.Source);
                }
                else
                {
                    events.Publish(new IntentRejected(typeof(T).Name, e.Tick, e.Source, e.Sequence, reason));
                }
            }
            _due.Clear();
        }
    }
}

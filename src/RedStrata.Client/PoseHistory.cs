using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;

namespace RedStrata.Client;

/// <summary>
/// The last poses of the entities by server tick, and the clock that plays them. The clock runs at an even pace a fixed time behind
/// the newest snapshot, so packets that are late, lost or in a burst do not show. Nothing is guessed beyond the newest pose.
/// </summary>
internal sealed class PoseHistory
{
    /// <summary>What moves faster than this in metres per second was teleported: it is shown at one place or the other, not between.</summary>
    private const double TeleportSpeed = 100;

    /// <summary>Largest change of the pace at which poses are played. Movement looks the same up to about this.</summary>
    private const double MaxPaceChange = 0.05;

    /// <summary>Seconds of error after which the clock is set and not corrected, for example after the connection stood still.</summary>
    private const double SetAfterSeconds = 0.5;

    /// <summary>With three ticks, two snapshots lost in a row leave no gap.</summary>
    private const double MinDelayTicks = 3;

    private readonly int _tickRate;
    private readonly double _delayTicks;
    private readonly int _size;
    private readonly Dictionary<uint, Track> _tracks = new();
    private readonly Stack<Track> _free = new();
    private double _newest; // estimate of the newest server tick, without the jitter of the arrivals
    private bool _started;

    public PoseHistory(int tickRate, double delaySeconds)
    {
        _tickRate = tickRate;
        _delayTicks = Math.Max(delaySeconds * tickRate, MinDelayTicks);
        _size = Math.Clamp((int)Math.Ceiling((_delayTicks * 1.5) + (0.1 * tickRate)) + 4, 8, 256);
    }

    /// <summary>Server tick that is shown now.</summary>
    public double Now { get; private set; }

    /// <summary>Takes note of a snapshot, before its poses.</summary>
    public void Arrived(long tick)
    {
        if (!_started || Math.Abs(tick - _newest) > SetAfterSeconds * _tickRate)
        {
            _started = true;
            _newest = tick;
            Now = tick - _delayTicks;
            return;
        }

        // The estimate follows the early ones quickly and the late ones slowly, because a packet is late more often than early.
        double early = tick - _newest;
        _newest += early * (early > 0 ? 0.2 : 0.02);
    }

    public void Add(uint id, long tick, in Pose pose)
    {
        if (!_tracks.TryGetValue(id, out Track? track))
        {
            track = _free.TryPop(out Track? old) ? old : new Track(_size);
            track.Count = 0;
            _tracks.Add(id, track);
        }

        int slot = track.Count % _size;
        track.Ticks[slot] = tick;
        track.Poses[slot] = pose;
        track.Count++;
    }

    /// <summary>Drops the entities that were not in the snapshot of this tick.</summary>
    public void DropOthers(long tick)
    {
        foreach ((uint id, Track track) in _tracks)
        {
            if (track.Ticks[(track.Count - 1) % _size] == tick) continue;
            _tracks.Remove(id);
            _free.Push(track);
        }
    }

    public void Advance(double seconds)
    {
        if (!_started) return;
        double ticks = seconds * _tickRate;
        _newest += ticks;
        double error = _newest - _delayTicks - Now;
        Now += ticks * (1 + Math.Clamp(error / _tickRate, -MaxPaceChange, MaxPaceChange));
    }

    public bool TryGet(uint id, out Pose pose)
    {
        pose = default;
        if (!_tracks.TryGetValue(id, out Track? track)) return false;
        int newest = track.Count - 1;
        int oldest = Math.Max(0, track.Count - _size);
        int i = newest;
        while (i > oldest && track.Ticks[i % _size] > Now) i--;
        pose = track.Poses[i % _size];
        long from = track.Ticks[i % _size];
        if (i == newest || from >= Now) return true;

        Pose next = track.Poses[(i + 1) % _size];
        double ticks = track.Ticks[(i + 1) % _size] - from;
        if ((next.Position - pose.Position).Length > TeleportSpeed * ticks / _tickRate) return true;
        double t = (Now - from) / ticks;
        pose = new Pose(Double3.Lerp(pose.Position, next.Position, t), pose.Yaw + (Math.IEEERemainder(next.Yaw - pose.Yaw, Math.Tau) * t));
        return true;
    }

    private sealed class Track(int size)
    {
        public readonly long[] Ticks = new long[size];
        public readonly Pose[] Poses = new Pose[size];
        public int Count;
    }
}

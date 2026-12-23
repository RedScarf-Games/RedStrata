namespace RedStrata.Net.Transport;

/// <summary>
/// Byte token bucket limiting outgoing bandwidth. A rate of 0 means unlimited. How much may leave
/// in one burst follows the packet loss: a short queue on the way must not be overrun by every update.
/// </summary>
internal sealed class SendBudget
{
    // The longest pause between two refills that is made up for; it bounds the burst.
    private const int MaxBurstMs = 100;

    // Loss counts above one packet in ten: random loss stays below that, an overrun queue does not.
    // It is judged over few packets until the first loss, then over more to tell the two apart.
    private const int StartSamplePackets = 32;
    private const int SamplePackets = 64;
    private const int LossDivisor = 10;

    // Clean samples needed before the burst grows past the size that last lost packets.
    private const int SamplesPerProbe = 4;

    private readonly double _bytesPerMs;
    private readonly double _minBurst;
    private readonly int _mtu;
    private double _tokens;
    private long _lastMs;
    private bool _started;
    private double _burstLimit;
    private double _lossyBurst = double.PositiveInfinity;
    private bool _limited;
    private int _resolved;
    private int _lost;
    private int _cleanSamples;
    private ulong _ignoreUpTo;

    /// <summary>
    /// Creates a bucket. The burst is what the rate allows between two refills (at most 100 ms of it),
    /// so that a connection that is updated rarely still reaches its rate. It starts at four MTUs,
    /// grows while packets arrive, shrinks when they are lost and never goes below four MTUs.
    /// </summary>
    public SendBudget(int bytesPerSecond, int mtu)
    {
        Unlimited = bytesPerSecond <= 0;
        _bytesPerMs = bytesPerSecond / 1000.0;
        _minBurst = 4.0 * mtu;
        _mtu = mtu;
        _tokens = _minBurst;
        _burstLimit = _minBurst;
    }

    /// <summary>True when no rate limit applies.</summary>
    public bool Unlimited { get; }

    /// <summary>Adds tokens for the time elapsed since the last refill.</summary>
    public void Refill(long nowMs)
    {
        if (Unlimited)
        {
            return;
        }
        if (!_started)
        {
            _started = true;
            _lastMs = nowMs;
            return;
        }
        long elapsed = nowMs - _lastMs;
        if (elapsed <= 0)
        {
            return;
        }
        _lastMs = nowMs;
        double earned = System.Math.Min(elapsed, MaxBurstMs) * _bytesPerMs;
        // One MTU on top keeps the remainder that was too small to send with last time.
        double burst = System.Math.Max(_minBurst, earned + _mtu);
        if (burst > _burstLimit)
        {
            burst = _burstLimit;
            _limited |= _tokens + earned > burst;
        }
        _tokens = System.Math.Min(burst, _tokens + earned);
    }

    /// <summary>True when at least <paramref name="bytes"/> tokens are available.</summary>
    public bool CanSpend(int bytes) => Unlimited || _tokens >= bytes;

    /// <summary>Records whether a packet arrived, once the acknowledgements have settled it.</summary>
    /// <param name="packet">Its sequence number.</param>
    /// <param name="lost">True when it was never acknowledged.</param>
    /// <param name="lastSent">The newest sequence number sent so far.</param>
    public void OnPacketResolved(ulong packet, bool lost, ulong lastSent)
    {
        // Packets sent before the last shrink say nothing about the new size.
        if (packet <= _ignoreUpTo)
        {
            return;
        }
        _resolved++;
        if (lost)
        {
            _lost++;
        }
        if (_resolved < (double.IsPositiveInfinity(_lossyBurst) ? StartSamplePackets : SamplePackets))
        {
            return;
        }
        if (_lost * LossDivisor > _resolved)
        {
            _burstLimit = System.Math.Max(_minBurst, _burstLimit * (_lost * 2 > _resolved ? 0.5 : 0.75));
            _lossyBurst = _burstLimit;
            _cleanSamples = 0;
            _ignoreUpTo = lastSent;
        }
        else if (_limited && (_lost <= 1 || !double.IsPositiveInfinity(_lossyBurst)))
        {
            Grow();
        }
        _limited = false;
        _resolved = 0;
        _lost = 0;
    }

    private void Grow()
    {
        if (double.IsPositiveInfinity(_lossyBurst))
        {
            _burstLimit *= 2;
        }
        else if (_burstLimit + _mtu <= _lossyBurst)
        {
            _burstLimit += _mtu;
        }
        else if (++_cleanSamples >= SamplesPerProbe)
        {
            _cleanSamples = 0;
            _burstLimit += _mtu;
            _lossyBurst = _burstLimit;
        }
        // Nothing larger than the longest catch-up is ever used.
        _burstLimit = System.Math.Min(_burstLimit, System.Math.Max(_minBurst, MaxBurstMs * _bytesPerMs + _mtu));
    }

    /// <summary>Consumes tokens for bytes actually written to the wire.</summary>
    public void Spend(int bytes)
    {
        if (!Unlimited)
        {
            _tokens -= bytes;
        }
    }
}

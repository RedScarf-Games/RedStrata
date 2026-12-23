using System;

namespace RedStrata.Net.Transport;

/// <summary>Smoothed round-trip time and retransmission timeout per RFC 6298 (bounded to [100, 2000] ms).</summary>
internal sealed class RttEstimator
{
    /// <summary>Lower bound for the retransmission timeout in milliseconds.</summary>
    public const int MinRtoMs = 100;

    /// <summary>Upper bound for the retransmission timeout in milliseconds.</summary>
    public const int MaxRtoMs = 2000;

    private const int InitialRtoMs = 1000;

    private double _srtt;
    private double _rttvar;
    private bool _hasSample;

    /// <summary>Smoothed RTT in milliseconds (0 until the first sample).</summary>
    public double SmoothedMs => _srtt;

    /// <summary>RTT variance in milliseconds.</summary>
    public double VarianceMs => _rttvar;

    /// <summary>True once at least one RTT sample has been taken.</summary>
    public bool HasSample => _hasSample;

    /// <summary>Current retransmission timeout in whole milliseconds.</summary>
    public int RtoMs
    {
        get
        {
            if (!_hasSample)
            {
                return InitialRtoMs;
            }
            double rto = _srtt + Math.Max(1.0, 4.0 * _rttvar);
            int ms = (int)Math.Ceiling(rto);
            return Math.Clamp(ms, MinRtoMs, MaxRtoMs);
        }
    }

    /// <summary>Feeds one RTT sample (milliseconds). Callers must skip retransmitted packets (Karn's rule).</summary>
    public void Sample(double rttMs)
    {
        if (rttMs < 0)
        {
            return;
        }
        if (!_hasSample)
        {
            _srtt = rttMs;
            _rttvar = rttMs / 2.0;
            _hasSample = true;
            return;
        }
        _rttvar = 0.75 * _rttvar + 0.25 * Math.Abs(_srtt - rttMs);
        _srtt = 0.875 * _srtt + 0.125 * rttMs;
    }
}

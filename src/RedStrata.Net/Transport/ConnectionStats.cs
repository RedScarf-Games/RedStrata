namespace RedStrata.Net.Transport;

/// <summary>Snapshot of counters and timing for one transport connection.</summary>
public struct ConnectionStats
{
    /// <summary>Smoothed round-trip time in milliseconds (0 before the first sample).</summary>
    public double RttMs { get; internal set; }

    /// <summary>Current retransmission timeout in milliseconds.</summary>
    public int RtoMs { get; internal set; }

    /// <summary>Datagrams sent, including keep-alives and acks.</summary>
    public long PacketsSent { get; internal set; }

    /// <summary>Authenticated datagrams received.</summary>
    public long PacketsReceived { get; internal set; }

    /// <summary>Bytes sent on the wire.</summary>
    public long BytesSent { get; internal set; }

    /// <summary>Bytes received on the wire (accepted datagrams only).</summary>
    public long BytesReceived { get; internal set; }

    /// <summary>Reliable fragments retransmitted.</summary>
    public long Resends { get; internal set; }

    /// <summary>Datagrams dropped for malformed header, wrong token or truncation.</summary>
    public long DroppedBad { get; internal set; }

    /// <summary>Datagrams dropped as replays or duplicates.</summary>
    public long DroppedReplay { get; internal set; }

    /// <summary>Datagrams dropped because authentication failed.</summary>
    public long DroppedAuth { get; internal set; }

    /// <summary>Monotonic time in milliseconds of the last accepted (authenticated, non-replay) datagram.</summary>
    public long LastReceiveMs { get; internal set; }

    /// <summary>Estimated loss fraction: retransmitted packets over packets sent (0..1).</summary>
    public double LossEstimate { get; internal set; }
}

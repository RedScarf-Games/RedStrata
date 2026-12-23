using System;

namespace RedStrata.Replication.Session;

/// <summary>Bridge between session transport and entity replication, so the session layer does not depend on entity classes.</summary>
public interface ISessionEntityPort
{
    /// <summary>Called on the server when a client acknowledges entity snapshots.</summary>
    /// <param name="snapshotId">Id of the last entity snapshot the client has applied. Validated by the port.</param>
    /// <param name="earlier">Which of the 32 before it were applied too: bit i stands for <c>snapshotId - 1 - i</c>.</param>
    void OnAck(ulong snapshotId, uint earlier);

    /// <summary>Called on the client with a raw entity-channel payload.</summary>
    /// <param name="payload">Payload exactly as received; valid only for the duration of the call.</param>
    void OnEntityPayload(ReadOnlySpan<byte> payload);

    /// <summary>
    /// Client side: returns true once when a new snapshot id has been applied and should be acknowledged.
    /// <see cref="ClientSession"/> calls this after each <c>Update</c> and sends at most one ack per call.
    /// The default implementation never requests an ack.
    /// </summary>
    /// <param name="snapshotId">Snapshot id to acknowledge.</param>
    /// <param name="earlier">See <see cref="OnAck"/>.</param>
    bool TryGetAck(out ulong snapshotId, out uint earlier)
    {
        snapshotId = 0;
        earlier = 0;
        return false;
    }
}

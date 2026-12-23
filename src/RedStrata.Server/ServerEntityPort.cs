using RedStrata.Replication;
using RedStrata.Replication.Session;

namespace RedStrata.Server;

/// <summary>Routes client entity-snapshot acknowledgements from a session into its <see cref="ClientView"/>.</summary>
internal sealed class ServerEntityPort : ISessionEntityPort
{
    private readonly ClientView _view;

    /// <summary>Creates a port for one connection's view.</summary>
    public ServerEntityPort(ClientView view) => _view = view;

    /// <summary>
    /// Accepts a client's applied snapshot ids. Zero and ids beyond the server's range are ignored;
    /// <see cref="ClientView.Acknowledge"/> additionally ignores ids that were never sent.
    /// </summary>
    /// <param name="snapshotId">Newest snapshot id the client reports as applied.</param>
    /// <param name="earlier">Mask of the 32 snapshots before it that were applied too.</param>
    public void OnAck(ulong snapshotId, uint earlier)
    {
        if (snapshotId == 0 || snapshotId > long.MaxValue) return;
        _view.Acknowledge((long)snapshotId, earlier);
    }

    /// <inheritdoc />
    public void OnEntityPayload(System.ReadOnlySpan<byte> payload)
    {
        // Server never receives entity payloads from clients.
    }
}

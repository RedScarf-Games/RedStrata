using RedStrata.Replication;
using RedStrata.Replication.Session;

namespace RedStrata.Server;

/// <summary>Per-connection state: session, replication view and ack port.</summary>
internal sealed class ConnectionLink
{
    /// <summary>Creates a link.</summary>
    public ConnectionLink(ServerSession session, ClientView view, ServerEntityPort port)
    {
        Session = session;
        View = view;
        Port = port;
    }

    /// <summary>Session carrying handshake, chunks and entity payloads.</summary>
    public ServerSession Session { get; }

    /// <summary>Replication view for this client.</summary>
    public ClientView View { get; }

    /// <summary>The server has asked to disconnect it and builds nothing more for it.</summary>
    public bool Dropping { get; set; }

    /// <summary>Ack port feeding <see cref="View"/>.</summary>
    public ServerEntityPort Port { get; }
}

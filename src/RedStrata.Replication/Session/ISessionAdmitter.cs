using RedStrata.Net;

namespace RedStrata.Replication.Session;

/// <summary>Decides whether a session that sent a valid hello may join, and assigns its identity.</summary>
public interface ISessionAdmitter
{
    /// <summary>Admits the connection or returns a reject reason. On success fills the welcome fields.</summary>
    bool TryAdmit(ConnectionId connection, in HelloMessage hello, out SessionRejectReason reason, out uint netId, out ulong serverTick);
}

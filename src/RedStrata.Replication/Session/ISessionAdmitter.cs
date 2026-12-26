using RedStrata.Net;

namespace RedStrata.Replication.Session;

/// <summary>What an <see cref="ISessionAdmitter"/> says about a client.</summary>
public enum SessionAdmission : byte
{
    /// <summary>The client may not join.</summary>
    Refused = 0,
    /// <summary>The client is in.</summary>
    Admitted = 1,
    /// <summary>Not known yet. The session asks again.</summary>
    Waiting = 2,
}

/// <summary>Decides whether a session that sent a valid hello may join, and assigns its identity.</summary>
public interface ISessionAdmitter
{
    /// <summary>
    /// Admits the connection or returns a reject reason. On success fills the welcome fields. After <see cref="SessionAdmission.Waiting"/> it is
    /// called again with the same hello, once per <see cref="ServerSession.Decide"/>, until it answers or the connection ends.
    /// </summary>
    SessionAdmission Admit(ConnectionId connection, in HelloMessage hello, out SessionRejectReason reason, out uint netId, out ulong serverTick);
}

using System;
using RedStrata.Net;
using RedStrata.Replication.Session;

namespace RedStrata.Server;

/// <summary>Describes an admitted player for the module spawn hook.</summary>
/// <param name="Name">Validated, non-empty player name.</param>
/// <param name="Connection">Transport connection of the player.</param>
public sealed record PlayerJoin(string Name, ConnectionId Connection)
{
    /// <summary>Id under which the server stores the player, see <see cref="JoinDecision.Accept"/>.</summary>
    public ulong PlayerId { get; init; }
}

/// <summary>A player who wants to join, for <see cref="GameServerContext.AdmitPlayer"/>.</summary>
/// <param name="Name">Name from the client. It is not empty, not too long, not banned and has no control characters, but nobody proved it.</param>
/// <param name="Login">What <c>RemoteWorldOptions.Login</c> made, at most 4096 bytes. Not trusted: check every length.</param>
/// <param name="Binding">The 32 bytes that the client got for its login. A signature over them is good for this connection only.</param>
/// <param name="Connection">Transport connection of the player.</param>
/// <param name="Address">Address of the client, for example to limit attempts.</param>
public sealed record JoinRequest(string Name, ReadOnlyMemory<byte> Login, ReadOnlyMemory<byte> Binding, ConnectionId Connection, NetAddress Address);

/// <summary>Answer of a game to a <see cref="JoinRequest"/>. The default value refuses.</summary>
public readonly record struct JoinDecision
{
    private readonly SessionRejectReason _reason;

    private JoinDecision(bool accepted, ulong playerId, string? name, SessionRejectReason reason)
    {
        Accepted = accepted;
        PlayerId = playerId;
        Name = name;
        _reason = reason;
    }

    /// <summary>True when the player may join.</summary>
    public bool Accepted { get; }

    /// <summary>Id of an accepted player.</summary>
    public ulong PlayerId { get; }

    /// <summary>Name that replaces the one of the request; null keeps it.</summary>
    public string? Name { get; }

    /// <summary>Why the player is refused, <see cref="SessionRejectReason.None"/> when accepted.</summary>
    public SessionRejectReason Reason => Accepted ? SessionRejectReason.None
        : _reason == SessionRejectReason.None ? SessionRejectReason.LoginRefused : _reason;

    /// <summary>Lets the player in.</summary>
    /// <param name="playerId">
    /// Id under which the server stores the player, the same at every visit and another one for every player. A second player with the id of one who is
    /// online is refused.
    /// </param>
    /// <param name="name">Name to use instead of that of the request. The same rules apply to it.</param>
    public static JoinDecision Accept(ulong playerId, string? name = null) => new(true, playerId, name, SessionRejectReason.None);

    /// <summary>Refuses the player. A game has reasons of its own from <see cref="SessionRejectReason.FirstOfGame"/> on.</summary>
    public static JoinDecision Refuse(SessionRejectReason reason = SessionRejectReason.LoginRefused) => new(false, 0, null, reason);
}

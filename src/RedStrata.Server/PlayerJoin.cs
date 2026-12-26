using System;
using System.Threading.Tasks;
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

    private JoinDecision(Task<JoinDecision> later)
        : this(false, 0, null, SessionRejectReason.None)
    {
        Later = later;
    }

    private JoinDecision(bool accepted, ulong playerId, string? name, SessionRejectReason reason)
    {
        Accepted = accepted;
        PlayerId = playerId;
        Name = name;
        _reason = reason;
    }

    /// <summary>True when the player may join.</summary>
    public bool Accepted { get; }

    /// <summary>True when the player takes the place of one with the same id who is online.</summary>
    public bool Replaces { get; private init; }

    /// <summary>The answer that is still to come, null when this is one.</summary>
    internal Task<JoinDecision>? Later { get; }

    /// <summary>Id of an accepted player.</summary>
    public ulong PlayerId { get; }

    /// <summary>Name that replaces the one of the request; null keeps it.</summary>
    public string? Name { get; }

    /// <summary>Why the player is refused, <see cref="SessionRejectReason.None"/> when accepted.</summary>
    public SessionRejectReason Reason => Accepted ? SessionRejectReason.None
        : _reason == SessionRejectReason.None ? SessionRejectReason.LoginRefused : _reason;

    /// <summary>Lets the player in.</summary>
    /// <param name="playerId">
    /// Id under which the server stores the player, the same at every visit and another one for every player.
    /// </param>
    /// <param name="name">Name to use instead of that of the request. The same rules apply to it.</param>
    /// <param name="replace">
    /// What happens when a player with this id is online, for example because the old connection broke and nobody noticed yet. False refuses the new
    /// one with <see cref="SessionRejectReason.NameRejected"/>. True removes the old one with <see cref="SessionRejectReason.Replaced"/>, and the new
    /// one goes on with the same state, also when the server is full. Only for a login that proves who the player is.
    /// </param>
    public static JoinDecision Accept(ulong playerId, string? name = null, bool replace = false) =>
        new(true, playerId, name, SessionRejectReason.None) { Replaces = replace };

    /// <summary>
    /// Answers later, for example when a file or another machine was asked. The server goes on meanwhile and takes the answer in the first step after
    /// the task ended. The task may run on any thread, so it must not touch the world. When it fails, the connection is closed; when it takes longer
    /// than <see cref="GameServerOptions.LoginSeconds"/>, the player is refused with <see cref="SessionRejectReason.LoginTimeout"/>. Nobody waits for
    /// the task when the client leaves.
    /// </summary>
    public static JoinDecision Wait(Task<JoinDecision> answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        return new JoinDecision(answer);
    }

    /// <summary>Refuses the player. A game has reasons of its own from <see cref="SessionRejectReason.FirstOfGame"/> on.</summary>
    public static JoinDecision Refuse(SessionRejectReason reason = SessionRejectReason.LoginRefused) => new(false, 0, null, reason);
}

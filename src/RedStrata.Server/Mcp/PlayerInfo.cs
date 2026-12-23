using RedStrata.Core.Mathematics;

namespace RedStrata.Server.Mcp;

/// <summary>Snapshot of a connected player as reported by the host.</summary>
/// <param name="Name">Display name.</param>
/// <param name="NetId">Network identifier of the player's connection.</param>
/// <param name="Position">Last known world position.</param>
public sealed record PlayerInfo(string Name, uint NetId, Double3 Position);

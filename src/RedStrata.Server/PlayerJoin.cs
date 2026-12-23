using RedStrata.Net;

namespace RedStrata.Server;

/// <summary>Describes an admitted player for the module spawn hook.</summary>
/// <param name="Name">Validated, non-empty player name from the hello message.</param>
/// <param name="Connection">Transport connection of the player.</param>
public sealed record PlayerJoin(string Name, ConnectionId Connection);

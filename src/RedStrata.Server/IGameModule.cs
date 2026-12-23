namespace RedStrata.Server;

/// <summary>
/// A game plugin. Modules are registered before the world is built: they add component codecs,
/// set the player spawn hook and position source, and register intent handlers.
/// </summary>
public interface IGameModule
{
    /// <summary>Called once during <see cref="GameServer"/> construction, before the codec registry is frozen.</summary>
    /// <param name="ctx">Registration context.</param>
    void Register(GameServerContext ctx);
}

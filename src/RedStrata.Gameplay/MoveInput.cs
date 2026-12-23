using RedStrata.Simulation;

namespace RedStrata.Gameplay;

/// <summary>
/// What a player wants to do in one step. The default value stands still. It carries no speed: the rules own it, and a
/// client sends a run flag in its own command. Values are cleaned by <see cref="Player.Step"/>, so bytes from a network
/// may be passed on as they are.
/// </summary>
/// <param name="Ahead">-1 to 1 along <paramref name="Yaw"/>. Analog values are kept.</param>
/// <param name="Side">-1 to 1 to the right of <paramref name="Yaw"/>.</param>
/// <param name="Yaw">Walk direction in radians.</param>
/// <param name="Jump">Jump from the ground; rise while swimming or flying.</param>
public readonly record struct MoveInput(double Ahead, double Side, double Yaw, bool Jump) : IIntent
{
    /// <summary>
    /// Dive while swimming, sink while flying. Together with <see cref="Jump"/> the height stays. Does nothing on land. A
    /// client that writes its own command bytes must send it too.
    /// </summary>
    public bool Down { get; init; }
}

using System;

namespace RedStrata.Platform;

/// <summary>
/// Buttons of a gamepad, named by position: <see cref="South"/> is A on an Xbox pad and the cross on a PlayStation pad.
/// </summary>
[Flags]
public enum GamepadButtons : ushort
{
    None = 0,
    South = 1 << 0,
    East = 1 << 1,
    West = 1 << 2,
    North = 1 << 3,
    LeftShoulder = 1 << 4,
    RightShoulder = 1 << 5,

    /// <summary>The left trigger is pulled at least half way.</summary>
    LeftTrigger = 1 << 6,

    /// <summary>The right trigger is pulled at least half way.</summary>
    RightTrigger = 1 << 7,

    /// <summary>The small button on the left: View, Select or Share.</summary>
    Back = 1 << 8,

    /// <summary>The small button on the right: Menu or Options.</summary>
    Start = 1 << 9,

    /// <summary>The left stick is pushed in.</summary>
    LeftStick = 1 << 10,

    /// <summary>The right stick is pushed in.</summary>
    RightStick = 1 << 11,
    DPadUp = 1 << 12,
    DPadDown = 1 << 13,
    DPadLeft = 1 << 14,
    DPadRight = 1 << 15,
}

/// <summary>
/// A gamepad as the last pump saw it. <see cref="Pressed"/> holds the buttons that went down since the pump before, also when they are up again.
/// Sticks are -1 to 1, positive to the right and up, triggers 0 to 1. No dead zone is applied. The default value is "no gamepad".
/// </summary>
public readonly record struct GamepadState(
    bool Connected, GamepadButtons Down, GamepadButtons Pressed,
    float LeftX, float LeftY, float RightX, float RightY, float LeftTrigger, float RightTrigger);

/// <summary>A game window that reads gamepads.</summary>
public interface IGamepadWindow : IGameWindow
{
    /// <summary>
    /// The gamepad that was used last; it stays chosen until another one is used or it is unplugged. Without focus a connected gamepad reads
    /// as released.
    /// </summary>
    GamepadState Gamepad { get; }
}

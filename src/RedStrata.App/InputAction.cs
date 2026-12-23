using System;

namespace RedStrata.App;

/// <summary>
/// Something the player can do, triggered by any of its buttons. Made by <see cref="InputMap.Bind"/> or
/// <see cref="InputMap.BindAlways"/>. It reads as released while the window has no focus and in an unattended run; one of
/// <see cref="InputMap.Bind"/> also while a menu is open and while the game wants the mouse but does not have it.
/// </summary>
public sealed class InputAction
{
    internal InputAction(InputMap map, UInt128 buttons, bool always)
    {
        Map = map;
        Buttons = buttons;
        Always = always;
    }

    /// <summary>Down now. In <see cref="GameApp.OnStep"/> also true for a tap since the last step.</summary>
    public bool Held => Map.IsHeld(Buttons, Always);

    /// <summary>
    /// Once per press: for one <see cref="GameApp.OnFrame"/>, and for the first <see cref="GameApp.OnStep"/> after it. Several presses
    /// between two steps count as one.
    /// </summary>
    public bool Pressed => Map.IsPressed(Buttons, Always);

    internal InputMap Map { get; }

    internal UInt128 Buttons { get; set; }

    /// <summary>Made by <see cref="InputMap.BindAlways"/>.</summary>
    internal bool Always { get; }
}

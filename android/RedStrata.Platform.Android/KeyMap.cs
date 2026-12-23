using Android.Views;

namespace RedStrata.Platform.Android;

/// <summary>Keys of a hardware keyboard.</summary>
internal static class KeyMap
{
    public static Key Map(Keycode code) => code switch
    {
        >= Keycode.A and <= Keycode.Z => Key.A + (code - Keycode.A),
        >= Keycode.Num0 and <= Keycode.Num9 => Key.D0 + (code - Keycode.Num0),
        >= Keycode.F1 and <= Keycode.F5 => Key.F1 + (code - Keycode.F1),
        Keycode.Space => Key.Space,
        Keycode.Escape => Key.Escape,
        Keycode.Enter => Key.Enter,
        Keycode.Tab => Key.Tab,
        Keycode.Del => Key.Backspace,
        Keycode.ForwardDel => Key.Delete,
        Keycode.ShiftLeft => Key.LeftShift,
        Keycode.ShiftRight => Key.RightShift,
        Keycode.CtrlLeft => Key.LeftControl,
        Keycode.CtrlRight => Key.RightControl,
        Keycode.AltLeft => Key.LeftAlt,
        Keycode.AltRight => Key.RightAlt,
        Keycode.DpadUp => Key.Up,
        Keycode.DpadDown => Key.Down,
        Keycode.DpadLeft => Key.Left,
        Keycode.DpadRight => Key.Right,
        _ => Key.None,
    };
}

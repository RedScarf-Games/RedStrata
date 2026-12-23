using System;
using RedStrata.Platform;

namespace RedStrata.App;

/// <summary>A key or a mouse button. <see cref="Key.None"/> and the default value stand for no button.</summary>
public readonly struct InputButton
{
    /// <summary>Mouse buttons follow the keys in the bit sets of <see cref="InputMap"/>.</summary>
    internal const int FirstMouseBit = (int)Key.Count;
    internal const int MouseButtonCount = (int)MouseButton.Forward + 1;

    private readonly int _bit;

    private InputButton(int bit) => _bit = bit;

    internal UInt128 Mask => _bit == (int)Key.None ? 0 : UInt128.One << _bit;

    public static implicit operator InputButton(Key key) =>
        key is >= Key.None and < Key.Count ? new InputButton((int)key) : throw new ArgumentOutOfRangeException(nameof(key), key, "Unknown key.");

    public static implicit operator InputButton(MouseButton button) =>
        (int)button is >= 0 and < MouseButtonCount
            ? new InputButton(FirstMouseBit + (int)button)
            : throw new ArgumentOutOfRangeException(nameof(button), button, "Unknown mouse button.");
}

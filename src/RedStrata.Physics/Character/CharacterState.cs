using RedStrata.Core.Mathematics;

namespace RedStrata.Physics.Character;

/// <summary>Movement mode of a character.</summary>
public enum CharacterMode : byte
{
    /// <summary>Gravity, collision, stepping, and ground snapping.</summary>
    Walking = 0,
    /// <summary>Velocity set directly from input; still collides.</summary>
    Flying = 1,
    /// <summary>Velocity set directly from input; ignores collision.</summary>
    Noclip = 2,
}

/// <summary>Mutable character state, advanced by <see cref="CharacterController.Step"/>.</summary>
public struct CharacterState
{
    /// <summary>Feet-center position.</summary>
    public Double3 Position;
    /// <summary>Velocity in m/s.</summary>
    public Double3 Velocity;
    public bool OnGround;
    public bool InFluid;
    public CharacterMode Mode;

    public CharacterState(Double3 feet, CharacterMode mode = CharacterMode.Walking)
    {
        Position = feet;
        Velocity = default;
        OnGround = false;
        InFluid = false;
        Mode = mode;
    }
}

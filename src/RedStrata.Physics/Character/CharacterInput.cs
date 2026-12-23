using RedStrata.Core.Mathematics;

namespace RedStrata.Physics.Character;

/// <summary>Per-step intent. <see cref="Move"/> components are clamped to unit length; X/Z drive walking, all three drive flying and swimming.</summary>
public readonly struct CharacterInput
{
    public readonly Double3 Move;
    public readonly bool Jump;

    public CharacterInput(Double3 move, bool jump)
    {
        Move = move;
        Jump = jump;
    }
}

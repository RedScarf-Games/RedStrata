using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;

namespace RedStrata.Entities;

/// <summary>
/// How the own player of a game moves. The server and the client must use the same <see cref="Read"/> and <see cref="Step"/>;
/// then the prediction is exact, apart from what the client cannot know, such as a push by somebody else. The client gives it to a
/// <c>PredictedBody</c>; the rules need no client module for it.
/// </summary>
/// <typeparam name="TState">All that one step reads and changes: position, velocity, whether it stands on ground and so on.</typeparam>
/// <typeparam name="TInput">What the player holds down in one step.</typeparam>
public interface IPrediction<TState, TInput>
    where TState : struct
    where TInput : struct
{
    /// <summary>Writes an input for the server, 1 to 64 bytes.</summary>
    void Write(in TInput input, ByteWriter writer);

    /// <summary>Reads what <see cref="Write"/> wrote. The client predicts with this too, so rounding is the same on both sides.</summary>
    TInput Read(ref ByteReader reader);

    /// <summary>Moves by one step. After a snapshot it is called again for all steps that the server has not made yet.</summary>
    void Step(ref TState state, in TInput input, double seconds);

    /// <summary>The state that the server sent for the own player. False when a part is missing.</summary>
    bool TryRead(EntityWorld entities, Entity self, out TState state);

    /// <summary>Where a state is.</summary>
    Double3 PositionOf(in TState state);
}

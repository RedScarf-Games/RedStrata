using RedStrata.World;

namespace RedStrata.World.Generation;

/// <summary>A versioned recipe that registers its stages on a <see cref="GenerationGraph"/>.</summary>
public interface IWorldGenerator
{
    GeneratorKey Key { get; }

    /// <summary>Registers stages. Must not keep references to the graph after returning.</summary>
    void Build(GenerationGraph g);
}

using System;
using RedStrata.Core.Mathematics;
using RedStrata.World;
using RedStrata.World.Generation;

namespace RedStrata.Gameplay;

/// <summary>
/// Terrain from one height per column, in whole blocks (<see cref="HeightAt"/>) or in steps of 1/256 m (<see cref="SurfaceAt"/>).
/// Override one of the two.
/// </summary>
/// <remarks>
/// The methods run on worker threads and must be pure: keep no mutable state, use <c>RedStrata.Core.Determinism</c> for
/// noise and randomness, doubles and integers only. Raise the version whenever the output changes: a save remembers which
/// generator made it and does not open with another one.
/// </remarks>
public abstract class HeightGenerator : IWorldGenerator
{
    /// <summary>Highest number of metres that <see cref="Fixed"/> holds.</summary>
    private const int HeightLimit = int.MaxValue >> Fixed.Shift;

    /// <summary>Creates a generator with the identity that saves remember.</summary>
    protected HeightGenerator(string name, int version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Key = new GeneratorKey(name, version);
    }

    /// <inheritdoc />
    public GeneratorKey Key { get; }

    /// <summary>Y of the first empty cell above the ground in column (x, z). Clamped to the world layout.</summary>
    protected virtual int HeightAt(ulong seed, int x, int z) =>
        throw new NotSupportedException(GetType().Name + " must override " + nameof(HeightAt) + " or " + nameof(SurfaceAt) + ".");

    /// <summary>
    /// Real height of the ground in column (x, z), by default <see cref="HeightAt"/>. Clamped to the world layout. Where it ends
    /// inside a cell, the block of that cell needs <see cref="MaterialFlags.Layered"/>; any other block fills its cell.
    /// </summary>
    protected virtual Fixed SurfaceAt(ulong seed, int x, int z) =>
        Fixed.FromCells(Math.Clamp(HeightAt(seed, x, z), -HeightLimit, HeightLimit));

    /// <summary>Block of a ground cell. <paramref name="depth"/> is 0 for the top block, also a partly filled one, and grows downwards.</summary>
    protected abstract MaterialId BlockAt(ulong seed, int x, int y, int z, int depth);

    /// <summary>
    /// Adds extra stages, such as caves and water. A column stage that changes the height or adds cavities must require
    /// the stage named <c>height</c>. A material stage added here is asked before <see cref="BlockAt"/>, so it can place ore.
    /// </summary>
    protected virtual void AddStages(GenerationGraph graph)
    {
    }

    /// <inheritdoc />
    public void Build(GenerationGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        graph.AddColumn(new HeightStage(this));
        AddStages(graph);
        graph.AddMaterial(new BlockStage(this)); // last: it answers for every ground cell
    }

    private sealed class HeightStage(HeightGenerator owner) : IColumnStage
    {
        public string Name => "height";
        public int Radius => 0;
        public string[] Requires => [];

        public void Apply(int x, int z, ref ColumnSample sample, StageContext context)
        {
            Fixed surface = owner.SurfaceAt(context.Seed, x, z);
            sample.Surface = Fixed.Min(Fixed.Max(surface, Fixed.FromCells(context.Layout.MinY)), Fixed.FromCells(context.Layout.MaxY));
        }
    }

    private sealed class BlockStage(HeightGenerator owner) : IMaterialStage
    {
        public string Name => "blocks";
        public int Radius => 0;

        public bool TryGetMaterial(int x, int y, int z, in ColumnSample sample, StageContext context, out MaterialId material)
        {
            material = owner.BlockAt(context.Seed, x, y, z, sample.Surface.CeilCell - 1 - y); // a partial top cell is the top block
            return true;
        }
    }
}

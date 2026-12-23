using System;
using System.Collections.Generic;
using RedStrata.Core;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Simulation;

/// <summary>Kind of a recorded voxel edit.</summary>
public enum VoxelOpKind : byte
{
    /// <summary>Sets terrain material and fluid of one cell.</summary>
    SetSpan,
    /// <summary>Sets or clears the block state of one cell.</summary>
    SetBlock,
    /// <summary>Removes the block or terrain of one cell.</summary>
    Excavate,
    /// <summary>Clears the block and sets the terrain material.</summary>
    Fill,
}

/// <summary>One recorded voxel edit. Plain struct; no closures.</summary>
public struct VoxelOp
{
    /// <summary>Edit kind.</summary>
    public VoxelOpKind Kind;
    /// <summary>Target cell.</summary>
    public Int3 Cell;
    /// <summary>Material argument (SetSpan terrain, Fill material).</summary>
    public MaterialId Material;
    /// <summary>Fluid argument (SetSpan only).</summary>
    public MaterialId Fluid;
    /// <summary>Block argument (SetBlock only).</summary>
    public BlockStateId Block;
}

/// <summary>State passed to custom precondition predicates.</summary>
public readonly struct TransactionCheckContext
{
    /// <summary>Creates a context.</summary>
    public TransactionCheckContext(EntityWorld entities, VoxelWorld? voxels)
    {
        Entities = entities;
        Voxels = voxels;
    }

    /// <summary>Entity world at the commit point.</summary>
    public EntityWorld Entities { get; }

    /// <summary>Voxel world at the commit point, or null when none was supplied.</summary>
    public VoxelWorld? Voxels { get; }
}

internal enum PreconditionKind : byte
{
    EntityAlive,
    EntityHas,
    CellMaterial,
    CellBlock,
    Custom,
}

internal struct Precondition
{
    public PreconditionKind Kind;
    public Entity Entity;
    public Int3 Cell;
    public ushort Value;
    public Func<EntityWorld, Entity, bool>? HasCheck;
    public Func<TransactionCheckContext, bool>? Custom;
}

/// <summary>Conflict key: a voxel cell (Kind 0: A,B,C = x,y,z) or an entity (Kind 1: A,B = index, generation).</summary>
internal readonly struct ClaimKey : IEquatable<ClaimKey>
{
    public readonly byte Kind;
    public readonly long A;
    public readonly long B;
    public readonly long C;

    public ClaimKey(byte kind, long a, long b, long c)
    {
        Kind = kind;
        A = a;
        B = b;
        C = c;
    }

    public bool Equals(ClaimKey other) => Kind == other.Kind && A == other.A && B == other.B && C == other.C;

    public override bool Equals(object? obj) => obj is ClaimKey k && Equals(k);

    public override int GetHashCode() => HashCode.Combine(Kind, A, B, C);
}

/// <summary>
/// A unit of atomic world change: voxel edits, entity commands, preconditions and claimed keys.
/// Pooled by <see cref="TransactionCoordinator"/>; do not keep references after Submit.
/// </summary>
public sealed class WorldTransaction
{
    internal readonly List<VoxelOp> Ops = new(16);
    internal readonly List<Precondition> Preconditions = new(8);
    internal readonly List<ClaimKey> Claims = new(16);

    /// <summary>Creates an empty transaction. Use <see cref="TransactionCoordinator.Begin"/> instead.</summary>
    internal WorldTransaction()
    {
        Commands = new CommandBuffer();
    }

    /// <summary>Owning source id; primary ordering key at commit.</summary>
    public int SourceId { get; private set; }

    /// <summary>Per-source sequence; secondary ordering key at commit.</summary>
    public ulong Sequence { get; private set; }

    /// <summary>Entity commands applied after voxel edits. Prefer the claiming helpers on this type.</summary>
    public CommandBuffer Commands { get; }

    /// <summary>Number of recorded voxel edits.</summary>
    public int VoxelOpCount => Ops.Count;

    /// <summary>Number of claimed keys.</summary>
    public int ClaimCount => Claims.Count;

    internal void Initialize(int sourceId, ulong sequence)
    {
        SourceId = sourceId;
        Sequence = sequence;
    }

    /// <summary>Clears all recorded state while keeping list capacity.</summary>
    internal void Reset()
    {
        Ops.Clear();
        Preconditions.Clear();
        Claims.Clear();
        Commands.Clear();
    }

    /// <summary>Records a terrain set on one cell.</summary>
    public void SetSpan(Int3 cell, MaterialId material, MaterialId fluid)
    {
        Claim(CellKey(cell));
        Ops.Add(new VoxelOp { Kind = VoxelOpKind.SetSpan, Cell = cell, Material = material, Fluid = fluid });
    }

    /// <summary>Records a block set (or clear with <see cref="BlockStateId.None"/>) on one cell.</summary>
    public void SetBlock(Int3 cell, BlockStateId state)
    {
        Claim(CellKey(cell));
        Ops.Add(new VoxelOp { Kind = VoxelOpKind.SetBlock, Cell = cell, Block = state });
    }

    /// <summary>Records an excavation of one cell.</summary>
    public void Excavate(Int3 cell)
    {
        Claim(CellKey(cell));
        Ops.Add(new VoxelOp { Kind = VoxelOpKind.Excavate, Cell = cell });
    }

    /// <summary>Records a fill of one cell with a material.</summary>
    public void Fill(Int3 cell, MaterialId material)
    {
        Claim(CellKey(cell));
        Ops.Add(new VoxelOp { Kind = VoxelOpKind.Fill, Cell = cell, Material = material });
    }

    /// <summary>Requires the entity to be alive at commit time.</summary>
    public void ExpectAlive(Entity entity)
    {
        Preconditions.Add(new Precondition { Kind = PreconditionKind.EntityAlive, Entity = entity });
    }

    /// <summary>Requires the entity to carry component <typeparamref name="T"/> at commit time.</summary>
    public void ExpectHas<T>(Entity entity) where T : unmanaged
    {
        Func<EntityWorld, Entity, bool> check = static (w, e) => w.Has<T>(e);
        Preconditions.Add(new Precondition { Kind = PreconditionKind.EntityHas, Entity = entity, HasCheck = check });
    }

    /// <summary>Requires a cell's effective terrain material to equal <paramref name="material"/>.</summary>
    public void ExpectCell(Int3 cell, MaterialId material)
    {
        Preconditions.Add(new Precondition { Kind = PreconditionKind.CellMaterial, Cell = cell, Value = material.Value });
    }

    /// <summary>Requires a cell's block state to equal <paramref name="state"/>.</summary>
    public void ExpectBlock(Int3 cell, BlockStateId state)
    {
        Preconditions.Add(new Precondition { Kind = PreconditionKind.CellBlock, Cell = cell, Value = state.Value });
    }

    /// <summary>Escape hatch for rare checks. The delegate may allocate; avoid on hot paths.</summary>
    public void Expect(Func<TransactionCheckContext, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        Preconditions.Add(new Precondition { Kind = PreconditionKind.Custom, Custom = predicate });
    }

    /// <summary>Creates a pending entity in the transaction's command buffer.</summary>
    public PendingEntity CreateEntity() => Commands.Create();

    /// <summary>Queues destruction of an entity and claims it.</summary>
    public void Destroy(Entity entity)
    {
        Claim(EntityKey(entity));
        Commands.Destroy(entity);
    }

    /// <summary>Queues addition of a component and claims the entity.</summary>
    public void Add<T>(Entity entity, in T value) where T : unmanaged
    {
        Claim(EntityKey(entity));
        Commands.Add(entity, in value);
    }

    /// <summary>Queues a component write and claims the entity.</summary>
    public void Set<T>(Entity entity, in T value) where T : unmanaged
    {
        Claim(EntityKey(entity));
        Commands.Set(entity, in value);
    }

    /// <summary>Queues removal of a component and claims the entity.</summary>
    public void Remove<T>(Entity entity) where T : unmanaged
    {
        Claim(EntityKey(entity));
        Commands.Remove<T>(entity);
    }

    /// <summary>Claims an arbitrary cell without editing it (read-dependency protection).</summary>
    public void ClaimCell(Int3 cell) => Claim(CellKey(cell));

    /// <summary>Claims an entity without editing it.</summary>
    public void ClaimEntity(Entity entity) => Claim(EntityKey(entity));

    private void Claim(ClaimKey key)
    {
        if (!Claims.Contains(key))
        {
            Claims.Add(key);
        }
    }

    private static ClaimKey CellKey(Int3 c) => new(0, c.X, c.Y, c.Z);

    private static ClaimKey EntityKey(Entity e) => new(1, e.Index, e.Generation, 0);
}

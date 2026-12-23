using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using RedStrata.Core;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Simulation;

/// <summary>
/// Collects <see cref="WorldTransaction"/>s during a tick and decides them at a single commit point.
/// Transactions commit in (SourceId, Sequence) order, so the outcome does not depend on submit order.
/// The first committed transaction to claim a key wins; later conflicting transactions are rejected.
/// </summary>
/// <remarks>
/// Not fully atomic. Voxel edits are rolled back on failure, including when entity playback fails after
/// the voxel edits were applied. Entity commands already played back before a failure are not undone,
/// and rollback does not restore <c>ObjectId</c> or column overlay state.
/// </remarks>
public sealed class TransactionCoordinator
{
    private static readonly Comparison<WorldTransaction> OrderComparison = static (a, b) =>
    {
        int c = a.SourceId.CompareTo(b.SourceId);
        return c != 0 ? c : a.Sequence.CompareTo(b.Sequence);
    };

    private readonly object _gate = new();
    private readonly Stack<WorldTransaction> _pool = new();
    private readonly Dictionary<int, ulong> _nextSequence = new();
    private readonly List<WorldTransaction> _submitted = new(64);
    private readonly HashSet<ClaimKey> _claimed = new();
    private readonly List<(Int3 Cell, MaterialId Terrain, MaterialId Fluid, BlockStateId Block, byte Fill, byte FillBelow)> _undo = new(64);

    /// <summary>Creates an empty coordinator.</summary>
    public TransactionCoordinator() { }

    /// <summary>Number of transactions submitted and waiting for the next commit.</summary>
    public int PendingCount
    {
        get { lock (_gate) { return _submitted.Count; } }
    }

    /// <summary>Takes a transaction from the pool, stamped with the next sequence for <paramref name="sourceId"/>.</summary>
    public WorldTransaction Begin(int sourceId)
    {
        lock (_gate)
        {
            _nextSequence.TryGetValue(sourceId, out ulong seq);
            _nextSequence[sourceId] = seq + 1;
            WorldTransaction tx = _pool.Count > 0 ? _pool.Pop() : new WorldTransaction();
            tx.Initialize(sourceId, seq);
            return tx;
        }
    }

    /// <summary>Queues a transaction obtained from <see cref="Begin"/> for the next <see cref="CommitAll"/>.</summary>
    public void Submit(WorldTransaction tx)
    {
        ArgumentNullException.ThrowIfNull(tx);
        lock (_gate) { _submitted.Add(tx); }
    }

    /// <summary>Returns an unsubmitted transaction to the pool without committing it.</summary>
    public void Release(WorldTransaction tx)
    {
        ArgumentNullException.ThrowIfNull(tx);
        lock (_gate)
        {
            tx.Reset();
            _pool.Push(tx);
        }
    }

    /// <summary>
    /// Decides every submitted transaction in (SourceId, Sequence) order, publishes one
    /// <see cref="TransactionResult"/> per transaction, and returns the number committed.
    /// </summary>
    public int CommitAll(EntityWorld entities, VoxelWorld? voxels, EventBus events, ulong tick)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(events);
        lock (_gate)
        {
            int committed = 0;
            try
            {
                System.MemoryExtensions.Sort(CollectionsMarshal.AsSpan(_submitted), OrderComparison);
                for (int i = 0; i < _submitted.Count; i++)
                {
                    WorldTransaction tx = _submitted[i];
                    TransactionOutcome outcome = Decide(tx, entities, voxels);
                    if (outcome == TransactionOutcome.Committed) committed++;
                    events.Publish(new TransactionResult(tx.SourceId, tx.Sequence, tick, outcome, Detail(outcome)));
                    tx.Reset();
                    _pool.Push(tx);
                }
            }
            finally
            {
                _submitted.Clear();
                _claimed.Clear();
                _undo.Clear();
            }
            return committed;
        }
    }

    private TransactionOutcome Decide(WorldTransaction tx, EntityWorld entities, VoxelWorld? voxels)
    {
        for (int i = 0; i < tx.Claims.Count; i++)
        {
            if (_claimed.Contains(tx.Claims[i])) return TransactionOutcome.Conflict;
        }

        if (!Preconditions(tx, entities, voxels)) return TransactionOutcome.PreconditionFailed;

        if (tx.Ops.Count > 0 && voxels is null) return TransactionOutcome.ApplyFailed;

        _undo.Clear();
        try
        {
            if (voxels is not null)
            {
                for (int i = 0; i < tx.Ops.Count; i++) ApplyVoxel(voxels, tx.Ops[i]);
            }
            tx.Commands.Playback(entities);
        }
        catch (Exception)
        {
            if (voxels is not null) Rollback(voxels);
            return TransactionOutcome.ApplyFailed;
        }

        for (int i = 0; i < tx.Claims.Count; i++) _claimed.Add(tx.Claims[i]);
        return TransactionOutcome.Committed;
    }

    private static bool Preconditions(WorldTransaction tx, EntityWorld entities, VoxelWorld? voxels)
    {
        for (int i = 0; i < tx.Preconditions.Count; i++)
        {
            Precondition p = tx.Preconditions[i];
            bool ok;
            switch (p.Kind)
            {
                case PreconditionKind.EntityAlive:
                    ok = entities.IsAlive(p.Entity);
                    break;
                case PreconditionKind.EntityHas:
                    ok = entities.IsAlive(p.Entity) && p.HasCheck is not null && p.HasCheck(entities, p.Entity);
                    break;
                case PreconditionKind.CellMaterial:
                    ok = voxels is not null && voxels.Cell(p.Cell).Material.Value == p.Value;
                    break;
                case PreconditionKind.CellBlock:
                    ok = voxels is not null && voxels.Cell(p.Cell).Block.Value == p.Value;
                    break;
                case PreconditionKind.Custom:
                    ok = p.Custom is not null && p.Custom(new TransactionCheckContext(entities, voxels));
                    break;
                default:
                    ok = false;
                    break;
            }
            if (!ok) return false;
        }
        return true;
    }

    private void ApplyVoxel(VoxelWorld voxels, in VoxelOp op)
    {
        // Snapshot first, but record the undo entry only after the apply succeeds, so a failing op
        // (which leaves the cell untouched) is never replayed during rollback.
        if (op.Kind != VoxelOpKind.Excavate && voxels.IsMissing(op.Cell))
        {
            throw new InvalidOperationException("The cell holds a placeholder for removed content; excavate it first.");
        }

        CellInfo prior = voxels.Cell(op.Cell);
        MaterialId terrain = voxels.TerrainMaterial(op.Cell);
        byte fill = voxels.TerrainFill(op.Cell);
        byte fillBelow = voxels.TerrainFill(op.Cell - Int3.UnitY);
        switch (op.Kind)
        {
            case VoxelOpKind.SetSpan:
                voxels.SetSpan(op.Cell, op.Material, op.Fluid);
                break;
            case VoxelOpKind.SetBlock:
                voxels.SetBlock(op.Cell, op.Block);
                break;
            case VoxelOpKind.Excavate:
                voxels.Excavate(op.Cell);
                break;
            case VoxelOpKind.Fill:
                voxels.Fill(op.Cell, op.Material);
                break;
        }
        _undo.Add((op.Cell, terrain, prior.Fluid, prior.Block, fill, fillBelow));
    }

    private void Rollback(VoxelWorld voxels)
    {
        for (int i = _undo.Count - 1; i >= 0; i--)
        {
            (Int3 cell, MaterialId terrain, MaterialId fluid, BlockStateId block, byte fill, byte fillBelow) = _undo[i];

            // Only what differs: in a region that is not loaded a write counts even when it changes nothing here.
            // The block goes first: beside a placeholder for removed terrain or fluid no block can be set.
            CellInfo now = voxels.Cell(cell);
            if (now.Block != block) voxels.SetBlock(cell, block);
            if (voxels.TerrainMaterial(cell) != terrain || now.Fluid != fluid || voxels.TerrainFill(cell) != fill)
            {
                voxels.SetSpan(cell, terrain, fluid, fill);
            }

            voxels.RestoreFill(cell - Int3.UnitY, fillBelow);
        }
        _undo.Clear();
    }

    private static string Detail(TransactionOutcome outcome) => outcome switch
    {
        TransactionOutcome.Committed => string.Empty,
        TransactionOutcome.Conflict => "claimed key already committed this tick",
        TransactionOutcome.PreconditionFailed => "precondition evaluated false",
        _ => "apply failed; voxel edits rolled back",
    };
}

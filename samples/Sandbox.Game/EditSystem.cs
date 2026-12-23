using RedStrata.Core.Diagnostics;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Simulation;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace Sandbox.Game;

/// <summary>
/// Drains bounded Dig and Place requests each tick and submits one WorldTransaction per request.
/// Requests beyond reach (6 m from the player's position) or on a missing player are dropped.
/// Two Place requests on one cell in one tick: the first claimant wins, the other conflicts.
/// </summary>
public sealed class EditSystem : ISystem
{
    /// <summary>Maximum edit reach in metres, measured from player position to cell centre.</summary>
    public const double ReachMetres = 6.0;

    /// <summary>Maximum queued edit requests per tick; excess requests are dropped.</summary>
    public const int QueueCapacity = 256;

    private readonly EditRequest[] _queue = new EditRequest[QueueCapacity];
    private int _head;
    private int _count;
    private int _sourceCounter;
    private readonly Logger _logger;
    private double _summaryElapsed;
    private int _dig;
    private int _place;
    private int _rejected;

    /// <summary>Creates the edit system. Writes a summary line at most once per second.</summary>
    public EditSystem(Logger logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "sandbox.edit";

    /// <inheritdoc />
    public SimPhase Phase => SimPhase.World;

    /// <summary>Number of requests currently queued.</summary>
    public int Pending => _count;

    /// <summary>Queues a request. Returns false when the queue is full.</summary>
    public bool Enqueue(Entity player, EditKind kind, Int3 cell, MaterialId material)
    {
        if (_count == QueueCapacity)
        {
            _rejected++;
            return false;
        }
        int slot = (_head + _count) % QueueCapacity;
        _queue[slot] = new EditRequest(player, kind, cell, material);
        _count++;
        return true;
    }

    /// <inheritdoc />
    public void Run(in TickContext ctx)
    {
        while (_count > 0)
        {
            EditRequest req = _queue[_head];
            _queue[_head] = default;
            _head = (_head + 1) % QueueCapacity;
            _count--;
            Apply(ctx, req);
        }
        FlushSummary(ctx.Dt);
    }

    private void FlushSummary(double dt)
    {
        _summaryElapsed += dt;
        if (_summaryElapsed < 1.0)
        {
            return;
        }
        if (_dig + _place + _rejected > 0)
        {
            _logger.Info($"edits last {_summaryElapsed:F1}s: dig={_dig} place={_place} rejected={_rejected}");
        }
        _summaryElapsed = 0;
        _dig = 0;
        _place = 0;
        _rejected = 0;
    }

    private void Apply(in TickContext ctx, EditRequest req)
    {
        if (!ctx.Entities.TryGet(req.Player, out Walker walker))
        {
            _rejected++;
            return;
        }
        Double3 pos = walker.Position;
        double dx = req.Cell.X + 0.5 - pos.X;
        double dy = req.Cell.Y + 0.5 - pos.Y;
        double dz = req.Cell.Z + 0.5 - pos.Z;
        if (dx * dx + dy * dy + dz * dz > ReachMetres * ReachMetres)
        {
            _rejected++;
            return;
        }
        if (req.Kind == EditKind.Dig)
        {
            _dig++;
        }
        else
        {
            _place++;
        }
        WorldTransaction tx = ctx.Transactions.Begin(++_sourceCounter);
        if (req.Kind == EditKind.Dig)
        {
            tx.Excavate(req.Cell);
        }
        else
        {
            tx.ClaimCell(req.Cell);
            tx.ExpectCell(req.Cell, MaterialId.Air);
            tx.Fill(req.Cell, req.Material);
        }
        ctx.Transactions.Submit(tx);
    }
}

/// <summary>Kind of queued voxel edit.</summary>
public enum EditKind : byte
{
    /// <summary>Remove the cell's material.</summary>
    Dig = 0,
    /// <summary>Fill an air cell with a material.</summary>
    Place = 1,
}

/// <summary>A validated edit waiting for the next World phase.</summary>
public readonly struct EditRequest
{
    /// <summary>Player that issued the request.</summary>
    public readonly Entity Player;
    /// <summary>Edit kind.</summary>
    public readonly EditKind Kind;
    /// <summary>Target cell.</summary>
    public readonly Int3 Cell;
    /// <summary>Material for Place requests.</summary>
    public readonly MaterialId Material;

    /// <summary>Creates an edit request.</summary>
    public EditRequest(Entity player, EditKind kind, Int3 cell, MaterialId material)
    {
        Player = player;
        Kind = kind;
        Cell = cell;
        Material = material;
    }
}

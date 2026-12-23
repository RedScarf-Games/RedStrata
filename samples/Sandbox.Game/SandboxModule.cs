using RedStrata.Core.Diagnostics;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Server;
using RedStrata.World;

namespace Sandbox.Game;

/// <summary>Sandbox game module: players move under gravity and can dig and place voxels.</summary>
public sealed class SandboxModule : IGameModule
{
    private const int SpawnX = 8;
    private const int SpawnZ = 8;
    private const double SpawnClearance = 0.05;
    private const double FallbackSpawnY = 64.0;

    private readonly Logger _logger;

    /// <summary>Creates the module. The logger receives rate-limited edit summaries.</summary>
    public SandboxModule(Logger logger = default)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public void Register(GameServerContext ctx)
    {
        Walker.Register(ctx.Codecs);
        var edits = new EditSystem(_logger);
        ctx.AddSystem(edits);

        ctx.PositionOf = e => ctx.Entities.TryGet(e, out Walker w) ? w.Position : default;
        ctx.SpawnPlayer = _ =>
        {
            Entity e = ctx.Entities.Create();
            ctx.Entities.Add(e, new Walker { Position = ResolveSpawnFeet(ctx) });
            return e;
        };

        var rules = new WalkRules(() => ctx.Collision, () => ctx.Fluids);
        ctx.OnInput((player, bytes) =>
        {
            WalkInput input = default; // Without an input the player stands, or falls.
            if (bytes.Length != 0)
            {
                var reader = new ByteReader(bytes);
                input = rules.Read(ref reader);
                reader.ExpectEnd();
            }

            rules.Step(ref ctx.Entities.Get<Walker>(player), in input, ctx.World.Simulation.Clock.TickSeconds);
        });

        // A message that is too short, too long or wrong throws, and the server drops and counts it.
        ctx.OnIntent(SandboxProtocol.Dig, (player, bytes) =>
        {
            var reader = new ByteReader(bytes);
            Int3 cell = SandboxProtocol.ReadCell(ref reader);
            reader.ExpectEnd();
            edits.Enqueue(player, EditKind.Dig, cell, MaterialId.Air);
        });
        ctx.OnIntent(SandboxProtocol.Place, (player, bytes) =>
        {
            var reader = new ByteReader(bytes);
            Int3 cell = SandboxProtocol.ReadCell(ref reader);
            var material = new MaterialId(reader.ReadU16());
            reader.ExpectEnd();
            if (!ctx.Materials.Contains(material) || !ctx.Materials.IsSolid(material)) throw new WireFormatException("Not a material to build with.");
            edits.Enqueue(player, EditKind.Place, cell, material);
        });
    }

    /// <summary>Finds the first solid cell below the top of the spawn column and returns the feet position just above it.</summary>
    private static Double3 ResolveSpawnFeet(GameServerContext ctx)
    {
        ctx.EnsureLoaded(new Int3(SpawnX, 0, SpawnZ));
        var layout = ctx.Voxels.Layout;
        for (int y = layout.MaxY - 1; y >= layout.MinY; y--)
        {
            if (ctx.Voxels.Solid(new Int3(SpawnX, y, SpawnZ)))
            {
                return new Double3(SpawnX + 0.5, y + 1 + SpawnClearance, SpawnZ + 0.5);
            }
        }
        return new Double3(SpawnX + 0.5, FallbackSpawnY, SpawnZ + 0.5);
    }
}

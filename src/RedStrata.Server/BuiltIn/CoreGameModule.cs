using System;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Server;

namespace RedStrata.Server.BuiltIn;

/// <summary>
/// Minimal built-in game module: replicated, persistent player position and a spawn rule
/// that places joining players on the terrain surface near the origin.
/// </summary>
public sealed class CoreGameModule : IGameModule
{
    /// <summary>Fallback spawn height in metres, used when no surface is found (region not loaded).</summary>
    public const double SpawnHeight = 96.0;

    /// <summary>Position component codec name.</summary>
    public const string PositionCodecName = "core.position";

    /// <summary>Maximum per-axis spawn offset from the origin in whole metres.</summary>
    private const int SpawnSpread = 5;

    /// <summary>Clearance above the surface in metres.</summary>
    private const double SurfaceClearance = 0.1;

    /// <inheritdoc/>
    public void Register(GameServerContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        ctx.Codecs.Register(ComponentCodec<Double3>.Blittable(
            PositionCodecName, 1, ComponentCodecFlags.Replicated | ComponentCodecFlags.Persistent));

        ctx.PositionOf = e => ctx.Entities.TryGet<Double3>(e, out Double3 p) ? p : Double3.Zero;
        ctx.SpawnPlayer = join =>
        {
            Double3 at = SpawnPosition(ctx, join.Name);
            var entity = ctx.Entities.Create();
            ctx.Entities.Add(entity, at);
            return entity;
        };
    }

    /// <summary>Computes a deterministic spawn point on the surface near the origin for a player name.</summary>
    /// <param name="ctx">Server context providing voxel and region access.</param>
    /// <param name="name">Player name; hashed to choose a stable offset.</param>
    /// <returns>Spawn position, or a fixed fallback height when no surface is found.</returns>
    internal static Double3 SpawnPosition(GameServerContext ctx, string name)
    {
        uint h = 2166136261u;
        for (int i = 0; i < name.Length; i++)
        {
            h = (h ^ name[i]) * 16777619u;
        }

        int span = SpawnSpread * 2 + 1;
        int ox = (int)(h % (uint)span) - SpawnSpread;
        int oz = (int)((h >> 16) % (uint)span) - SpawnSpread;
        int cx = ox;
        int cz = oz;

        ctx.EnsureLoaded(new Int3(cx, 0, cz));

        var layout = ctx.Voxels.Layout;
        for (int y = layout.MaxY - 1; y >= layout.MinY; y--)
        {
            if (ctx.Voxels.Solid(new Int3(cx, y, cz)))
            {
                return new Double3(cx + 0.5, y + 1 + SurfaceClearance, cz + 0.5);
            }
        }

        return new Double3(cx + 0.5, SpawnHeight, cz + 0.5);
    }
}

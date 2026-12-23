using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RedStrata.Core.Mathematics;
using RedStrata.Mcp.Schema;
using RedStrata.Mcp.Tools;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Server.Mcp;

/// <summary>Read-only world tools: cell, column, raycast, regions and chunks.</summary>
internal static class WorldMcpToolsQuery
{
    private const int MaxRaycastDistance = 512;
    private const int MaxRegionsOutput = 4096;

    /// <summary>Registers the read-only world query tools.</summary>
    internal static void Register(McpToolRegistry registry, IWorldToolHost host)
    {
        registry.Register("world.cell", "World cell", "Reads the material, block state and fluid of one voxel cell.",
            WorldMcpTools.CellSchema(), readOnly: true, destructive: false,
            handler: (args, ctx) => Cell(args, host), runOnHostThread: true);

        registry.Register("world.column", "World column", "Lists the terrain spans of one column (x, z), bottom to top. A span with fill ends fill/256 m above the bottom of its top cell.",
            McpSchema.Object()
                .Property("x", WorldMcpTools.CoordSchema("Column X coordinate."), true)
                .Property("z", WorldMcpTools.CoordSchema("Column Z coordinate."), true)
                .AdditionalProperties(false),
            readOnly: true, destructive: false,
            handler: (args, ctx) => Column(args, host), runOnHostThread: true);

        registry.Register("world.raycast", "World raycast",
            "Casts a ray through the voxel world and reports the first hit within maxDistance (at most 512 m).",
            McpSchema.Object()
                .Property("origin", WorldMcpTools.Vec3Schema("Ray origin in metres [x, y, z]."), true)
                .Property("direction", WorldMcpTools.Vec3Schema("Ray direction, components in [-1, 1], not all zero."), true)
                .Property("maxDistance", McpSchema.Number().Range(0, MaxRaycastDistance).Describe("Maximum distance in metres (0 to 512)."), true)
                .Property("mask", McpSchema.OneOf("solid", "opaque", "fluid", "any").Describe("Which material flags can be hit. Default solid."))
                .AdditionalProperties(false),
            readOnly: true, destructive: false,
            handler: (args, ctx) => Raycast(args, host), runOnHostThread: true);

        registry.Register("world.regions", "World regions", "Lists the region positions the host knows about.",
            McpSchema.Object()
                .Property("limit", McpSchema.Integer().Range(1, MaxRegionsOutput).Describe("Maximum regions listed (default 256)."))
                .AdditionalProperties(false),
            readOnly: true, destructive: false,
            handler: (args, ctx) => Regions(args, host), runOnHostThread: true);

        registry.Register("world.chunks", "World chunks", "Lists the chunks of one region and whether each has world deltas.",
            McpSchema.Object()
                .Property("regionX", WorldMcpTools.CoordSchema("Region X position."), true)
                .Property("regionZ", WorldMcpTools.CoordSchema("Region Z position."), true)
                .AdditionalProperties(false),
            readOnly: true, destructive: false,
            handler: (args, ctx) => Chunks(args, host), runOnHostThread: true);
    }

    private static Task<McpToolResult> Cell(McpArgs args, IWorldToolHost host)
    {
        VoxelWorld voxels = host.Voxels;
        Int3 cell = WorldMcpTools.RequireCell(args);
        WorldMcpTools.RequireInLayout(voxels, cell.Y);
        CellInfo info = voxels.Cell(cell);
        MaterialRegistry materials = voxels.Materials;
        string json = WorldMcpJson.Build(w =>
        {
            WorldMcpJson.WriteInt3(w, "cell", cell);
            w.WriteString("material", WorldMcpTools.MaterialName(materials, info.Material));
            if (info.Block.IsNone)
            {
                w.WriteNull("block");
            }
            else
            {
                w.WriteString("block", materials.BlockStateKey(info.Block));
            }
            w.WriteString("fluid", WorldMcpTools.MaterialName(materials, info.Fluid));
            w.WriteNumber("objectId", info.ObjectId);
        });
        return WorldMcpJson.Reply(json);
    }

    private static Task<McpToolResult> Column(McpArgs args, IWorldToolHost host)
    {
        int x = args.RequireInt("x", -WorldMcpTools.CoordLimit, WorldMcpTools.CoordLimit);
        int z = args.RequireInt("z", -WorldMcpTools.CoordLimit, WorldMcpTools.CoordLimit);
        VoxelWorld voxels = host.Voxels;
        TerrainSpan[] spans = voxels.ColumnSpans(x, z);
        MaterialRegistry materials = voxels.Materials;
        string json = WorldMcpJson.Build(w =>
        {
            w.WriteNumber("x", x);
            w.WriteNumber("z", z);
            w.WriteStartArray("spans");
            foreach (TerrainSpan span in spans)
            {
                w.WriteStartObject();
                w.WriteNumber("bottom", span.Bottom);
                w.WriteNumber("top", span.Top);
                w.WriteString("material", WorldMcpTools.MaterialName(materials, span.Material));
                w.WriteString("fluid", WorldMcpTools.MaterialName(materials, span.Fluid));
                if (span.Fill != 0) w.WriteNumber("fill", span.Fill); // of the top cell, in 1/256 m
                w.WriteEndObject();
            }
            w.WriteEndArray();
        });
        return WorldMcpJson.Reply(json);
    }

    private static Task<McpToolResult> Raycast(McpArgs args, IWorldToolHost host)
    {
        Double3 origin = WorldMcpTools.RequireVec3(args, "origin", -WorldMcpTools.CoordLimit, WorldMcpTools.CoordLimit);
        Double3 direction = WorldMcpTools.RequireVec3(args, "direction", -1, 1);
        if (direction.X * direction.X + direction.Y * direction.Y + direction.Z * direction.Z < 1e-12)
        {
            throw new McpArgumentException("'direction' must be non-zero.");
        }
        double maxDistance = WorldMcpTools.RequireDouble(args, "maxDistance", 0, MaxRaycastDistance);
        MaterialFlags mask = MaskFor(args.OptionalOneOf("mask", "solid", "solid", "opaque", "fluid", "any"));
        VoxelWorld voxels = host.Voxels;
        RaycastHit hit = voxels.Raycast(origin, direction, maxDistance, mask);
        MaterialRegistry materials = voxels.Materials;
        string json = WorldMcpJson.Build(w =>
        {
            w.WriteBoolean("hit", hit.Hit);
            if (hit.Hit)
            {
                w.WriteNumber("distance", hit.Distance);
                WorldMcpJson.WriteInt3(w, "cell", hit.Cell);
                WorldMcpJson.WriteInt3(w, "normal", hit.Normal);
                w.WriteString("material", WorldMcpTools.MaterialName(materials, hit.Material));
            }
        });
        return WorldMcpJson.Reply(json);
    }

    private static MaterialFlags MaskFor(string mask) => mask switch
    {
        "opaque" => MaterialFlags.Opaque,
        "fluid" => MaterialFlags.Fluid,
        "any" => MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Fluid | MaterialFlags.Collision,
        _ => MaterialFlags.Solid,
    };

    private static Task<McpToolResult> Regions(McpArgs args, IWorldToolHost host)
    {
        int limit = args.OptionalInt("limit", 256, 1, MaxRegionsOutput);
        var regions = new List<RegionPos>();
        host.CopyRegions(regions);
        int shown = Math.Min(limit, regions.Count);
        string json = WorldMcpJson.Build(w =>
        {
            w.WriteNumber("count", regions.Count);
            w.WriteBoolean("truncated", regions.Count > shown);
            w.WriteStartArray("regions");
            for (int i = 0; i < shown; i++)
            {
                w.WriteStartObject();
                w.WriteNumber("x", regions[i].X);
                w.WriteNumber("z", regions[i].Z);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        });
        return WorldMcpJson.Reply(json);
    }

    private static Task<McpToolResult> Chunks(McpArgs args, IWorldToolHost host)
    {
        var region = new RegionPos(
            args.RequireInt("regionX", -WorldMcpTools.CoordLimit, WorldMcpTools.CoordLimit),
            args.RequireInt("regionZ", -WorldMcpTools.CoordLimit, WorldMcpTools.CoordLimit));
        VoxelWorld voxels = host.Voxels;
        var chunks = new List<ChunkPos>();
        voxels.CopyChunkPositions(region, chunks);
        string json = WorldMcpJson.Build(w =>
        {
            w.WriteNumber("regionX", region.X);
            w.WriteNumber("regionZ", region.Z);
            w.WriteNumber("count", chunks.Count);
            w.WriteStartArray("chunks");
            foreach (ChunkPos chunk in chunks)
            {
                w.WriteStartObject();
                w.WriteNumber("x", chunk.X);
                w.WriteNumber("z", chunk.Z);
                w.WriteBoolean("hasDelta", voxels.HasDelta(chunk));
                w.WriteEndObject();
            }
            w.WriteEndArray();
        });
        return WorldMcpJson.Reply(json);
    }
}

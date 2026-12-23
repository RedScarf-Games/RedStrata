using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Simulation;
using RedStrata.World.Voxels;
using RedStrata.Mcp.Resources;
using RedStrata.Mcp.Schema;
using RedStrata.Mcp.Tools;

namespace RedStrata.Server.Mcp;

/// <summary>Entity query tools and the world summary resource.</summary>
internal static class WorldMcpToolsEntities
{
    private const int MaxQueryLimit = 200;
    private const int DefaultQueryLimit = 50;
    private const double MaxRadius = 256;

    /// <summary>Registers entities.query and entities.get.</summary>
    internal static void Register(McpToolRegistry registry, IWorldToolHost host)
    {
        registry.Register("entities.query", "Query entities",
            "Lists live entities, optionally filtered by component names and a centre and radius (at most 256 m).",
            McpSchema.Object()
                .Property("components", McpSchema.ArrayOf(McpSchema.String().MaxLength(128)).MaxItems(16)
                    .Describe("Component names every entity must have."))
                .Property("center", WorldMcpTools.Vec3Schema("Centre of the search in metres [x, y, z]."))
                .Property("radius", McpSchema.Number().Range(0, MaxRadius).Describe("Search radius in metres (0 to 256). Requires center."))
                .Property("limit", McpSchema.Integer().Range(1, MaxQueryLimit).Describe("Maximum entities listed (default 50, max 200)."))
                .AdditionalProperties(false),
            readOnly: true, destructive: false,
            handler: (args, ctx) => Query(args, host), runOnHostThread: true);

        registry.Register("entities.get", "Get entity",
            "Reads one entity by index and generation: its components and position if known.",
            McpSchema.Object()
                .Property("index", McpSchema.Integer().Range(0, int.MaxValue).Describe("Entity index."), true)
                .Property("generation", McpSchema.Integer().Range(0, int.MaxValue).Describe("Entity generation."), true)
                .AdditionalProperties(false),
            readOnly: true, destructive: false,
            handler: (args, ctx) => Get(args, host), runOnHostThread: true);
    }

    /// <summary>Registers the redstrata://world/summary resource.</summary>
    internal static void RegisterSummary(McpResourceRegistry resources, IWorldToolHost host)
    {
        resources.Register("redstrata://world/summary", "world-summary", "World summary",
            "Layout, counts, simulation clock and players of the running world.",
            _ => Task.FromResult(Summary(host)), mimeType: "application/json");
    }

    private static Task<McpToolResult> Query(McpArgs args, IWorldToolHost host)
    {
        int[] required = ResolveComponents(args, host);
        bool hasCenter = args.Has("center");
        Double3 center = default;
        double radiusSq = 0;
        if (hasCenter)
        {
            center = WorldMcpTools.RequireVec3(args, "center", -WorldMcpTools.CoordLimit, WorldMcpTools.CoordLimit);
            double radius = args.Has("radius") ? WorldMcpTools.RequireDouble(args, "radius", 0, MaxRadius) : MaxRadius;
            radiusSq = radius * radius;
        }
        else if (args.Has("radius"))
        {
            throw new McpArgumentException("radius requires center.");
        }
        int limit = args.OptionalInt("limit", DefaultQueryLimit, 1, MaxQueryLimit);

        EntityWorld world = host.Entities;
        var entities = new List<Entity>();
        int total = 0;
        QueryView view = world.Query().IncludeFrozen().IncludeDisabled().Build();
        foreach (ChunkView chunk in view.Chunks())
        {
            ReadOnlySpan<Entity> handles = chunk.Entities;
            for (int i = 0; i < handles.Length; i++)
            {
                Entity e = handles[i];
                if (!HasAll(world, host, e, required)) continue;
                if (hasCenter && !InRadius(host, e, center, radiusSq)) continue;
                total++;
                if (entities.Count < limit) entities.Add(e);
            }
        }

        string json = WorldMcpJson.Build(w =>
        {
            w.WriteNumber("total", total);
            w.WriteBoolean("truncated", total > entities.Count);
            w.WriteStartArray("entities");
            for (int i = 0; i < entities.Count; i++)
            {
                w.WriteStartObject();
                WriteEntity(w, host, entities[i], false);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        });
        return WorldMcpJson.Reply(json);
    }

    private static Task<McpToolResult> Get(McpArgs args, IWorldToolHost host)
    {
        var entity = new Entity(args.RequireInt("index", 0, int.MaxValue), args.RequireInt("generation", 0, int.MaxValue));
        if (!host.Entities.IsAlive(entity))
        {
            return Task.FromResult(McpToolResult.Error("Entity is not alive."));
        }
        string json = WorldMcpJson.Build(w => WriteEntity(w, host, entity, true));
        return WorldMcpJson.Reply(json);
    }

    private static int[] ResolveComponents(McpArgs args, IWorldToolHost host)
    {
        if (!args.Has("components")) return Array.Empty<int>();
        JsonElement list = args.Raw.GetProperty("components");
        if (list.ValueKind != JsonValueKind.Array) throw new McpArgumentException("components must be an array.");
        var ids = new int[list.GetArrayLength()];
        int n = 0;
        foreach (JsonElement item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String) throw new McpArgumentException("components entries must be strings.");
            string name = item.GetString() ?? string.Empty;
            if (!host.Codecs.TryGetId(name, out int id)) throw new McpArgumentException("Unknown component: " + name);
            ids[n++] = id;
        }
        return n == ids.Length ? ids : ids[..n];
    }

    private static bool HasAll(EntityWorld world, IWorldToolHost host, Entity e, int[] required)
    {
        for (int i = 0; i < required.Length; i++)
        {
            if (!host.Codecs[required[i]].Has(world, e)) return false;
        }
        return true;
    }

    private static bool InRadius(IWorldToolHost host, Entity e, Double3 center, double radiusSq)
    {
        if (!host.TryGetPosition(e, out Double3 p)) return false;
        double dx = p.X - center.X, dy = p.Y - center.Y, dz = p.Z - center.Z;
        return dx * dx + dy * dy + dz * dz <= radiusSq;
    }

    /// <summary>Writes the entity's properties; the caller opens and closes the enclosing object.</summary>
    private static void WriteEntity(Utf8JsonWriter w, IWorldToolHost host, Entity e, bool detailed)
    {
        w.WriteNumber("index", e.Index);
        w.WriteNumber("generation", e.Generation);
        if (host.TryGetPosition(e, out Double3 p)) WorldMcpJson.WriteDouble3(w, "position", p);
        if (detailed)
        {
            w.WriteStartArray("components");
            for (int i = 0; i < host.Codecs.Count; i++)
            {
                if (host.Codecs[i].Has(host.Entities, e)) w.WriteStringValue(host.Codecs[i].Name);
            }
            w.WriteEndArray();
        }
    }

    private static string Summary(IWorldToolHost host)
    {
        VoxelWorld voxels = host.Voxels;
        SimulationHost sim = host.Simulation;
        IReadOnlyList<PlayerInfo>? players = host.Players;
        return WorldMcpJson.Build(w =>
        {
            w.WriteStartObject("layout");
            w.WriteNumber("minY", voxels.Layout.MinY);
            w.WriteNumber("maxY", voxels.Layout.MaxY);
            w.WriteEndObject();
            w.WriteNumber("materials", voxels.Materials.MaterialCount);
            w.WriteNumber("blockStates", voxels.Materials.BlockStateCount);
            w.WriteNumber("loadedChunks", voxels.ChunkCount);
            w.WriteNumber("entities", host.Entities.EntityCount);
            w.WriteNumber("components", host.Codecs.Count);
            w.WriteStartObject("simulation");
            w.WriteNumber("tick", sim.Clock.TickNumber);
            w.WriteBoolean("paused", sim.Clock.Paused);
            w.WriteEndObject();
            if (players != null) w.WriteNumber("players", players.Count);
        });
    }
}

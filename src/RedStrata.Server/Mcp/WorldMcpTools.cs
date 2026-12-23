using System;
using System.Text.Json;
using RedStrata.Core.Mathematics;
using RedStrata.Mcp.Resources;
using RedStrata.Mcp.Schema;
using RedStrata.Mcp.Tools;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Server.Mcp;

/// <summary>
/// Registers the world, entity, simulation and server MCP tools against an <see cref="IWorldToolHost"/>.
/// Every tool runs on the host thread because the voxel world and entity world are single-threaded.
/// </summary>
public static class WorldMcpTools
{
    /// <summary>Largest absolute cell or chunk coordinate accepted by tools.</summary>
    internal const int CoordLimit = 1 << 24;

    /// <summary>Registers all world, entity, simulation and server tools.</summary>
    /// <param name="registry">Tool registry to add the tools to.</param>
    /// <param name="host">Host the tools operate on.</param>
    public static void Register(McpToolRegistry registry, IWorldToolHost host)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(host);
        WorldMcpToolsQuery.Register(registry, host);
        WorldMcpToolsEdit.Register(registry, host);
        WorldMcpToolsEntities.Register(registry, host);
        WorldMcpToolsSim.Register(registry, host);
    }

    /// <summary>
    /// Registers the <c>redstrata://world/summary</c> resource. This is separate from <see cref="Register"/>
    /// because resources live on the server's resource registry, not the tool registry.
    /// </summary>
    /// <param name="resources">Resource registry of the server.</param>
    /// <param name="host">Host the resource reads from.</param>
    public static void RegisterResources(McpResourceRegistry resources, IWorldToolHost host)
    {
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(host);
        WorldMcpToolsEntities.RegisterSummary(resources, host);
    }

    /// <summary>Reads a required finite double argument within bounds.</summary>
    internal static double RequireDouble(McpArgs args, string name, double min, double max)
    {
        if (!args.Raw.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number)
        {
            throw new McpArgumentException($"'{name}' must be a number.");
        }
        return CheckedComponent(value.GetDouble(), name, min, max);
    }

    /// <summary>Reads a required array of three finite numbers within bounds.</summary>
    internal static Double3 RequireVec3(McpArgs args, string name, double min, double max)
    {
        if (!args.Raw.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 3)
        {
            throw new McpArgumentException($"'{name}' must be an array of three numbers.");
        }
        return new Double3(
            ComponentAt(value, 0, name, min, max),
            ComponentAt(value, 1, name, min, max),
            ComponentAt(value, 2, name, min, max));
    }

    /// <summary>Reads the required x, y, z integer fields of a cell.</summary>
    internal static Int3 RequireCell(McpArgs args) => new Int3(
        args.RequireInt("x", -CoordLimit, CoordLimit),
        args.RequireInt("y", -CoordLimit, CoordLimit),
        args.RequireInt("z", -CoordLimit, CoordLimit));

    /// <summary>Throws when <paramref name="y"/> is outside the voxel world layout.</summary>
    internal static void RequireInLayout(VoxelWorld voxels, int y)
    {
        if (!voxels.Layout.ContainsY(y))
        {
            throw new McpArgumentException($"y {y} is outside the world layout.");
        }
    }

    /// <summary>Resolves a material key (or 'air') to its id.</summary>
    internal static MaterialId ResolveMaterial(VoxelWorld voxels, string name)
    {
        if (name == "air")
        {
            return MaterialId.Air;
        }
        if (!voxels.Materials.TryGetMaterial(name, out var id))
        {
            throw new McpArgumentException($"Unknown material '{name}'.");
        }
        return id;
    }

    /// <summary>Returns the key of a material id, or 'air' / 'unknown' for special or unregistered ids.</summary>
    internal static string MaterialName(MaterialRegistry registry, MaterialId id)
    {
        if (id.IsAir)
        {
            return "air";
        }
        return registry.Contains(id) ? registry.Material(id).Key : "unknown";
    }

    /// <summary>Schema for the x, y, z cell fields.</summary>
    internal static McpSchemaNode CellSchema() => McpSchema.Object()
        .Property("x", CoordSchema("Cell X coordinate."), true)
        .Property("y", CoordSchema("Cell Y coordinate (world height)."), true)
        .Property("z", CoordSchema("Cell Z coordinate."), true)
        .AdditionalProperties(false);

    /// <summary>Schema node for an integer coordinate.</summary>
    internal static McpSchemaNode CoordSchema(string description) =>
        McpSchema.Integer().Range(-CoordLimit, CoordLimit).Describe(description);

    /// <summary>Schema node for a three-number vector.</summary>
    internal static McpSchemaNode Vec3Schema(string description) =>
        McpSchema.ArrayOf(McpSchema.Number().Range(-CoordLimit, CoordLimit)).MaxItems(3).Describe(description);

    private static double ComponentAt(JsonElement array, int index, string name, double min, double max)
    {
        JsonElement item = array[index];
        if (item.ValueKind != JsonValueKind.Number)
        {
            throw new McpArgumentException($"'{name}' must contain only numbers.");
        }
        return CheckedComponent(item.GetDouble(), name, min, max);
    }

    private static double CheckedComponent(double value, string name, double min, double max)
    {
        if (!double.IsFinite(value) || value < min || value > max)
        {
            throw new McpArgumentException($"'{name}' must be finite and between {min} and {max}.");
        }
        return value;
    }
}

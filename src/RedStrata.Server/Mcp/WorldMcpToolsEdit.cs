using System;
using System.Threading.Tasks;
using RedStrata.Core.Mathematics;
using RedStrata.Mcp.Schema;
using RedStrata.Mcp.Tools;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Server.Mcp;

/// <summary>Destructive world edit tool: set, fill or excavate an axis-aligned box of cells.</summary>
internal static class WorldMcpToolsEdit
{
    private const int MaxBoxCells = 4096;

    /// <summary>Registers <c>world.edit</c>.</summary>
    internal static void Register(McpToolRegistry registry, IWorldToolHost host)
    {
        registry.Register("world.edit", "Edit world cells",
            "Sets, fills or excavates an axis-aligned box of at most 4096 cells. 'set' writes the material with no fluid, "
            + "'fill' writes the material over each cell, 'excavate' removes material. Destructive.",
            McpSchema.Object()
                .Property("op", McpSchema.OneOf("set", "fill", "excavate").Describe("Edit operation."), true)
                .Property("x1", WorldMcpTools.CoordSchema("First corner X."), true)
                .Property("y1", WorldMcpTools.CoordSchema("First corner Y."), true)
                .Property("z1", WorldMcpTools.CoordSchema("First corner Z."), true)
                .Property("x2", WorldMcpTools.CoordSchema("Opposite corner X."), true)
                .Property("y2", WorldMcpTools.CoordSchema("Opposite corner Y."), true)
                .Property("z2", WorldMcpTools.CoordSchema("Opposite corner Z."), true)
                .Property("material", McpSchema.String().MaxLength(128).Describe("Material key or 'air'. Required for set and fill."))
                .AdditionalProperties(false),
            readOnly: false, destructive: true,
            handler: (args, ctx) => Edit(args, host), runOnHostThread: true);
    }

    private static Task<McpToolResult> Edit(McpArgs args, IWorldToolHost host)
    {
        string op = args.RequireString("op", 16);
        if (op is not ("set" or "fill" or "excavate"))
        {
            throw new McpArgumentException("'op' must be set, fill or excavate.");
        }
        int minX = Math.Min(args.RequireInt("x1", -WorldMcpTools.CoordLimit, WorldMcpTools.CoordLimit),
            args.RequireInt("x2", -WorldMcpTools.CoordLimit, WorldMcpTools.CoordLimit));
        int maxX = Math.Max(args.RequireInt("x1", -WorldMcpTools.CoordLimit, WorldMcpTools.CoordLimit),
            args.RequireInt("x2", -WorldMcpTools.CoordLimit, WorldMcpTools.CoordLimit));
        int minY = Math.Min(args.RequireInt("y1", -WorldMcpTools.CoordLimit, WorldMcpTools.CoordLimit),
            args.RequireInt("y2", -WorldMcpTools.CoordLimit, WorldMcpTools.CoordLimit));
        int maxY = Math.Max(args.RequireInt("y1", -WorldMcpTools.CoordLimit, WorldMcpTools.CoordLimit),
            args.RequireInt("y2", -WorldMcpTools.CoordLimit, WorldMcpTools.CoordLimit));
        int minZ = Math.Min(args.RequireInt("z1", -WorldMcpTools.CoordLimit, WorldMcpTools.CoordLimit),
            args.RequireInt("z2", -WorldMcpTools.CoordLimit, WorldMcpTools.CoordLimit));
        int maxZ = Math.Max(args.RequireInt("z1", -WorldMcpTools.CoordLimit, WorldMcpTools.CoordLimit),
            args.RequireInt("z2", -WorldMcpTools.CoordLimit, WorldMcpTools.CoordLimit));

        // Check the plane first so the product cannot overflow a long.
        long plane = (long)(maxX - minX + 1) * (maxY - minY + 1);
        if (plane > MaxBoxCells || plane * (maxZ - minZ + 1) > MaxBoxCells)
        {
            throw new McpArgumentException($"Box exceeds the limit of {MaxBoxCells} cells.");
        }

        VoxelWorld voxels = host.Voxels;
        WorldMcpTools.RequireInLayout(voxels, minY);
        WorldMcpTools.RequireInLayout(voxels, maxY);
        MaterialId material = MaterialId.Air;
        if (op != "excavate")
        {
            material = WorldMcpTools.ResolveMaterial(voxels, args.RequireString("material", 128));
        }

        int cells = 0;
        int changed = 0;
        for (int y = minY; y <= maxY; y++)
        {
            for (int z = minZ; z <= maxZ; z++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    var cell = new Int3(x, y, z);
                    cells++;
                    switch (op)
                    {
                        case "set":
                            voxels.SetSpan(cell, material, MaterialId.Air);
                            changed++;
                            break;
                        case "fill":
                            voxels.Fill(cell, material);
                            changed++;
                            break;
                        default:
                            if (!voxels.Excavate(cell).IsAir)
                            {
                                changed++;
                            }
                            break;
                    }
                }
            }
        }

        string json = WorldMcpJson.Build(w =>
        {
            w.WriteString("op", op);
            w.WriteNumber("cells", cells);
            w.WriteNumber("changed", changed);
        });
        return WorldMcpJson.Reply(json);
    }
}

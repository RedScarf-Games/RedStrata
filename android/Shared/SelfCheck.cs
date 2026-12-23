// Measure builds only (RsMeasure=true). Release code generation has broken a copy silently once, so this compares what
// nobody would see going wrong: generated terrain against the same code on a desktop, and a saved world against what was
// written. Nothing here depends on Android, so a desktop program can compile the same file for the reference values.
#if RS_MEASURE
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Gameplay;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Measurement;

/// <summary>A freshly opened world and what the check may write into it.</summary>
internal readonly record struct CheckedWorld(GameWorld World, MaterialId[] Fills, BlockStateId[] States);

internal static class SelfCheck
{
    public const string Argument = "--selfcheck";

    private const int Extent = 56; // Columns -56..55 on both axes: 7 x 7 chunks across four regions.
    private const int Edits = 900;
    private const int BytesPerCell = 10;
    private const int BytesPerBox = 48;

    /// <summary>Generates, edits, saves, reopens and compares. Returns false when the world did not read back the same.</summary>
    public static bool CompareWorld(string name, string directory, Func<string, CheckedWorld> open, Action<string> print)
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }

        var cells = new Dictionary<Int3, CellInfo>();
        ulong generated, edited;
        CheckedWorld first = open(directory);
        using (GameWorld world = first.World)
        {
            world.LoadArea(default);
            generated = Hash(world, out long solid);
            print($"selfcheck {name}: generated={generated:X16} solidCells={solid}");
            Edit(first, cells);
            edited = Hash(world, out _);
            SaveReport saved = world.Save();
            print($"selfcheck {name}: edited={edited:X16} editedCells={cells.Count} saved={(saved.Ok ? "ok" : saved.Error)}");
            if (!saved.Ok || edited == generated)
            {
                return false;
            }
        }

        using (GameWorld world = open(directory).World)
        {
            world.LoadArea(default);
            int mismatches = 0;
            foreach ((Int3 cell, CellInfo expected) in cells)
            {
                if (world.Voxels.Cell(cell) != expected && mismatches++ < 3)
                {
                    print($"selfcheck {name}: cell {cell} is {world.Voxels.Cell(cell)}, was {expected}");
                }
            }

            ulong reloaded = Hash(world, out _);
            print($"selfcheck {name}: reloaded={reloaded:X16} cellMismatches={mismatches}");
            return mismatches == 0 && reloaded == edited;
        }
    }

    private static void Edit(CheckedWorld opened, Dictionary<Int3, CellInfo> cells)
    {
        GameWorld world = opened.World;
        WorldLayout layout = world.Voxels.Layout;
        var boxes = new List<Aabb>();
        for (int i = 0; i < Edits; i++)
        {
            int x = -50 + i * 37 % 101;
            int z = -50 + i * 53 % 99;
            boxes.Clear();
            world.Hosted.Collision.CollectBoxes(new Aabb(new Double3(x, layout.MinY, z), new Double3(x + 1.0, layout.MaxY, z + 1.0)), boxes);
            double top = layout.MinY;
            foreach (Aabb box in boxes)
            {
                top = Math.Max(top, box.Max.Y);
            }

            var cell = new Int3(x, (int)top - 4 + i % 7, z);
            if (!world.CanEdit(cell))
            {
                continue;
            }

            if (i % 3 == 0)
            {
                world.Voxels.Excavate(cell);
            }
            else if (i % 3 == 1 || opened.States.Length == 0)
            {
                world.Voxels.Fill(cell, opened.Fills[i % opened.Fills.Length]);
            }
            else
            {
                world.Voxels.SetBlock(cell, opened.States[i % opened.States.Length]);
            }

            cells[cell] = default;
        }

        foreach (Int3 cell in new List<Int3>(cells.Keys))
        {
            cells[cell] = world.Voxels.Cell(cell);
        }
    }

    // Every cell, then the collision boxes of the column: they carry the height of partial cells.
    internal static ulong Hash(GameWorld world, out long solidCells)
    {
        WorldLayout layout = world.Voxels.Layout;
        var bytes = new byte[(layout.MaxY - layout.MinY) * BytesPerCell];
        var boxBytes = new byte[BytesPerBox];
        var boxes = new List<Aabb>();
        ulong hash = 0;
        solidCells = 0;
        for (int x = -Extent; x < Extent; x++)
        {
            for (int z = -Extent; z < Extent; z++)
            {
                Span<byte> into = bytes;
                for (int y = layout.MinY; y < layout.MaxY; y++)
                {
                    CellInfo cell = world.Voxels.Cell(new Int3(x, y, z));
                    BinaryPrimitives.WriteUInt16LittleEndian(into, cell.Material.Value);
                    BinaryPrimitives.WriteUInt16LittleEndian(into[2..], cell.Block.Value);
                    BinaryPrimitives.WriteUInt16LittleEndian(into[4..], cell.Fluid.Value);
                    BinaryPrimitives.WriteInt32LittleEndian(into[6..], cell.ObjectId);
                    into = into[BytesPerCell..];
                    if (!cell.Material.IsAir)
                    {
                        solidCells++;
                    }
                }

                hash = XxHash64.Compute(bytes, hash);
                boxes.Clear();
                world.Hosted.Collision.CollectBoxes(new Aabb(new Double3(x, layout.MinY, z), new Double3(x + 1.0, layout.MaxY, z + 1.0)), boxes);
                foreach (Aabb box in boxes)
                {
                    Write(boxBytes, box.Min);
                    Write(boxBytes.AsSpan(24), box.Max);
                    hash = XxHash64.Compute(boxBytes, hash);
                }
            }
        }

        return hash;
    }

    private static void Write(Span<byte> into, Double3 value)
    {
        BinaryPrimitives.WriteDoubleLittleEndian(into, value.X);
        BinaryPrimitives.WriteDoubleLittleEndian(into[8..], value.Y);
        BinaryPrimitives.WriteDoubleLittleEndian(into[16..], value.Z);
    }
}
#endif

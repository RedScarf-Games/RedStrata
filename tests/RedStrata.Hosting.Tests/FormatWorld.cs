using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Hosting;
using RedStrata.Storage;
using RedStrata.World;
using RedStrata.World.Generation;

namespace RedStrata.Hosting.Tests;

/// <summary>
/// The small world stored in Fixtures, one folder per save format. It was written once by the engine of that format and is
/// never written again: every later engine must open it. <see cref="Build"/> stays for the fixture of the next format.
/// </summary>
internal static class FormatWorld
{
    public const ulong Seed = 77;
    public const ulong Player = 5;
    public static readonly Int3 Source = new(20, 0, 20);
    public static readonly string[] Materials = ["fix:rock", "fix:grass", "fix:reed", "fix:water"];
    /// <summary>The materials of the format 3 fixture. The older fixtures do not have the last one.</summary>
    public static readonly string[] NewMaterials = [.. Materials, "fix:sand"];
    public static readonly string[] Blocks = ["fix:brick", "fix:lamp", "fix:flower"];
    public static readonly byte[] PlayerRecord = [1, 2, 3, 250];

    private static readonly Int3 First = new(-24, -32, -24);
    private static readonly Int3 Last = new(144, 63, 40);

    public struct Spot
    {
        public int X;
        public int Z;
    }

    public struct Tag
    {
        public int Value;
    }

    public static string Folder(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    /// <summary>A registry with these keys in this order. Every key keeps the flags it has in <see cref="Materials"/>.</summary>
    public static MaterialRegistry Registry(string[] materials, string[] blocks)
    {
        var registry = new MaterialRegistry();
        foreach (string key in materials)
        {
            registry.RegisterMaterial(key, key switch
            {
                "fix:reed" => MaterialFlags.None,
                "fix:water" => MaterialFlags.Fluid,
                "fix:sand" => MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision | MaterialFlags.Layered,
                _ => MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision,
            });
        }

        foreach (string key in blocks)
        {
            string material = key == "fix:flower" ? "fix:reed" : key == "fix:lamp" ? "fix:grass" : "fix:rock";
            registry.TryGetMaterial(material, out MaterialId made); // air when that is gone too
            registry.RegisterBlockState(key, made);
        }

        return registry;
    }

    public static ComponentCodecRegistry Codecs()
    {
        var codecs = new ComponentCodecRegistry();
        codecs.Register(SpotCodec());
        codecs.Register(ComponentCodec<Tag>.Blittable("fix:tag", 1, ComponentCodecFlags.Persistent));
        return codecs;
    }

    public static IComponentCodec SpotCodec() => new ComponentCodec<Spot>("fix:spot", 1, ComponentCodecFlags.Persistent,
        static (in Spot s, ByteWriter w) =>
        {
            w.WriteI32(s.X);
            w.WriteI32(s.Z);
        },
        static (ref ByteReader r, ushort _) => new Spot { X = r.ReadI32(), Z = r.ReadI32() });

    public static HostedWorldOptions Options(string root, MaterialRegistry? materials = null, ComponentCodecRegistry? codecs = null)
    {
        materials ??= Registry(Materials, Blocks);
        materials.Freeze();
        codecs ??= Codecs();
        codecs.Freeze();
        return new HostedWorldOptions(root, new Ground(), Seed, new WorldLayout(-32, 64), materials)
        {
            Codecs = codecs,
            RegionOf = static (w, e) => WorldLayout.RegionOfCell(w.Get<Spot>(e).X, w.Get<Spot>(e).Z),
        };
    }

    /// <summary>
    /// Writes the world and, beside it, the text that <see cref="Dump"/> gives. With <paramref name="fills"/> it has partly filled
    /// cells and data of the game, which take format 3; without them its files are those of format 2.
    /// </summary>
    public static void Build(string root, bool fills)
    {
        var soil = new Soil();
        HostedWorldOptions Open() => fills ? NewOptions(root) with { RegionData = [soil] } : Options(root);
        using (var world = new HostedWorld(Open()))
        {
            if (fills) world.RegionLoaded += pos => soil.Values[pos] = 100 + pos.X;
            LoadAll(world);
            MaterialRegistry m = world.Voxels.Materials;
            world.Voxels.Excavate(new Int3(1, -1, 1));
            world.Voxels.Fill(new Int3(2, 3, 1), Material(m, "fix:rock"));
            world.Voxels.Fill(new Int3(3, 3, 1), Material(m, "fix:grass"));
            world.Voxels.SetSpan(new Int3(4, 3, 1), Material(m, "fix:reed"), MaterialId.Air);
            world.Voxels.SetBlock(new Int3(5, 3, 1), Block(m, "fix:brick"));
            world.Voxels.SetBlock(new Int3(6, 3, 1), Block(m, "fix:lamp"));
            world.Voxels.SetBlock(new Int3(7, 3, 1), Block(m, "fix:flower"));
            world.Voxels.SetBlock(new Int3(7, -20, 9), Block(m, "fix:lamp"));
            world.Voxels.SetBlock(new Int3(7, 63, 9), Block(m, "fix:brick"));
            world.Voxels.SetBlock(new Int3(-5, 0, -5), Block(m, "fix:lamp"));
            world.Voxels.SetSpan(new Int3(-6, 0, -5), MaterialId.Air, Material(m, "fix:water"));
            world.Voxels.SetBlock(new Int3(130, 5, 3), Block(m, "fix:brick"));
            world.Voxels.AddObject(new Int3(9, 2, 9), 1234);
            world.FluidSimulator.AddSource(Source, Material(m, "fix:water"));
            Add(world, 11, new Spot { X = 3, Z = 4 }, 111);
            Add(world, 12, new Spot { X = -7, Z = -8 }, -112);
            world.SetFocus([new Double3(20, 5, 20)]);
            for (int i = 0; i < 120; i++) world.Tick();
            if (fills)
            {
                MaterialId sand = Material(m, "fix:sand");
                for (int x = 0; x < 10; x++) world.Voxels.SetSurface(30 + x, 30, new Fixed(-200 + x * 57), sand);
                world.Voxels.SetSurface(-9, -20, new Fixed(1), sand);
                world.Voxels.SetSpan(new Int3(40, 5, 3), sand, Material(m, "fix:water"), 255);
                world.Voxels.SetSpan(new Int3(40, 9, 3), sand, MaterialId.Air, 7);
                world.MarkRegionChanged(new RegionPos(1, -1)); // nothing else is stored there
            }

            world.WritePlayerRecord(Player, PlayerRecord);
            world.SaveAll();
        }

        using var stored = new HostedWorld(Open());
        LoadAll(stored);
        File.WriteAllLines(root + ".txt", Dump(stored));
    }

    public static void LoadAll(HostedWorld world)
    {
        for (int x = -1; x <= 1; x++)
        {
            for (int z = -1; z <= 0; z++) world.EnsureRegionLoaded(new RegionPos(x, z));
        }
    }

    /// <summary>Every cell that differs from the generated ground, by key, and every entity.</summary>
    public static List<string> Dump(HostedWorld world)
    {
        var lines = new List<string>();
        MaterialRegistry m = world.Voxels.Materials;
        for (int x = First.X; x <= Last.X; x++)
        {
            for (int z = First.Z; z <= Last.Z; z++)
            {
                for (int y = First.Y; y <= Last.Y; y++)
                {
                    var cell = new Int3(x, y, z);
                    var c = world.Voxels.Cell(cell);
                    string natural = y < 0 ? "fix:rock" : "air";
                    string terrain = m.Material(world.Voxels.TerrainMaterial(cell)).Key;
                    if (terrain == natural && c.Block.IsNone && c.Fluid.IsAir && c.ObjectId == 0) continue;
                    lines.Add($"{x} {y} {z} {terrain} {m.BlockStateKey(c.Block)} {m.Material(c.Fluid).Key} {c.ObjectId}"
                        + (world.Voxels.TerrainFill(cell) is var fill && fill != 0 ? " fill " + fill : ""));
                }
            }
        }

        foreach (ulong id in new ulong[] { 11, 12 })
        {
            if (!world.Entities.TryGetByPersistentId(id, out Entity entity)) continue;
            Spot spot = world.Entities.Get<Spot>(entity);
            string tag = world.Entities.Has<Tag>(entity) ? world.Entities.Get<Tag>(entity).Value.ToString() : "-";
            lines.Add($"entity {id} {spot.X} {spot.Z} {tag}");
        }

        return lines;
    }

    /// <summary><see cref="Options"/> with the materials of the format 3 fixture.</summary>
    public static HostedWorldOptions NewOptions(string root) => Options(root, Registry(NewMaterials, Blocks));

    /// <summary>Copies a fixture to a temporary folder, runs the test there and removes it.</summary>
    public static void With(string fixture, Action<string, string[]> body)
    {
        string root = Path.Combine(Path.GetTempPath(), "rs-format-" + Guid.NewGuid().ToString("N"));
        try
        {
            string source = Folder(fixture);
            foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                string target = Path.Combine(root, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }

            body(root, File.ReadAllLines(source + ".txt"));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Gives a world the format number 1. Its files must have the content of that format.</summary>
    public static void MakeOld(string root)
    {
        string path = Path.Combine(root, "manifest.rsm");
        File.WriteAllBytes(path, ManifestCodec.Encode(ManifestCodec.Decode(File.ReadAllBytes(path)) with { Format = 1 }));
    }

    public static MaterialId Material(MaterialRegistry m, string key) =>
        m.TryGetMaterial(key, out MaterialId id) ? id : throw new KeyNotFoundException(key);

    public static BlockStateId Block(MaterialRegistry m, string key) =>
        m.TryGetBlockState(key, out BlockStateId id) ? id : throw new KeyNotFoundException(key);

    private static void Add(HostedWorld world, ulong id, Spot spot, int tag)
    {
        Entity entity = world.Entities.Create();
        world.Entities.Add(entity, new PersistentId(id));
        world.Entities.Add(entity, spot);
        world.Entities.Add(entity, new Tag { Value = tag });
    }

    /// <summary>One number for each region.</summary>
    public sealed class Soil(ushort version = 1) : IRegionData
    {
        public readonly Dictionary<RegionPos, int> Values = new();
        public string Key => "fix:soil";
        public ushort Version => version;
        public int MaxBytes => 4;

        public bool Write(RegionPos region, ByteWriter output)
        {
            if (!Values.TryGetValue(region, out int value)) return false;
            output.WriteI32(value);
            return true;
        }

        public void Read(RegionPos region, ushort version, ReadOnlySpan<byte> data)
        {
            var r = new ByteReader(data);
            Values[region] = r.ReadI32();
            r.ExpectEnd();
        }
    }

    /// <summary>Rock below 0, air above.</summary>
    internal sealed class Ground(int version = 1) : IWorldGenerator
    {
        public GeneratorKey Key => new("fix:flat", version);

        public void Build(GenerationGraph g) => g.AddMaterial(new Rock());

        private sealed class Rock : IMaterialStage
        {
            public string Name => "fix:rock";
            public int Radius => 0;

            public bool TryGetMaterial(int x, int y, int z, in ColumnSample sample, StageContext context, out MaterialId material)
            {
                if (!context.Materials.TryGetMaterial("fix:rock", out material)) material = MaterialId.Air;
                return true;
            }
        }
    }
}

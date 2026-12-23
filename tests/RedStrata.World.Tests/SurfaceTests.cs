using System;
using System.Collections.Generic;
using RedStrata.Core.Determinism;
using RedStrata.Core.Jobs;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World.Voxels;

namespace RedStrata.World.Tests;

/// <summary>Materials with and without <see cref="MaterialFlags.Layered"/>.</summary>
internal sealed class LandFixture
{
    public const MaterialFlags Ground = MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision;
    public readonly MaterialRegistry Registry = new();
    public readonly MaterialId Stone;
    public readonly MaterialId Sand;
    public readonly MaterialId Snow;
    public readonly MaterialId Water;
    public readonly BlockStateId Plank;

    public LandFixture()
    {
        Stone = Registry.RegisterMaterial("test:stone", Ground);
        Sand = Registry.RegisterMaterial("test:sand", Ground | MaterialFlags.Layered);
        Snow = Registry.RegisterMaterial("test:snow", Ground | MaterialFlags.Layered);
        Water = Registry.RegisterMaterial("test:water", MaterialFlags.Fluid);
        Plank = Registry.RegisterBlockState("test:plank", Stone);
        Registry.Freeze();
    }

    public bool Layered(MaterialId id) => id == Sand || id == Snow;
}

/// <summary>Uneven land: tops of sand or stone at any height, some caves, water in the low places.</summary>
internal sealed class DuneField(LandFixture land, bool whole = false) : IBaseField
{
    private const int WaterLevel = 4;

    public GeneratorKey Key => new("test:dunes", 1);

    public void SampleColumn(int x, int z, ref ColumnSample sample)
    {
        sample.Clear();
        ulong roll = Hash64.Mix(Hash64.Mix(77, x), z);
        int raw = (int)(roll % (12 * 256)) - 2 * 256;
        sample.Surface = new Fixed(whole ? raw & ~255 : raw);
        sample.Biome = (byte)(roll >> 40 & 1);
        if ((roll >> 32) % 3 == 0) sample.AddCavity(-10, -6);
    }

    public MaterialId MaterialAt(int x, int y, int z, in ColumnSample sample)
    {
        if (sample.InCavity(y) || y >= sample.Surface.CeilCell) return default;
        return y >= sample.Surface.CeilCell - 2 && sample.Biome == 0 ? land.Sand : land.Stone;
    }

    public MaterialId FluidAt(int x, int y, int z, in ColumnSample sample) =>
        y >= sample.Surface.CeilCell && y < WaterLevel ? land.Water : default;
}

/// <summary>The same terrain as cells with an amount of 1 to 256, edited one step at a time.</summary>
internal sealed class ColumnModel
{
    public readonly MaterialId[] Material;
    public readonly MaterialId[] Fluid;
    public readonly int[] Amount;
    private readonly LandFixture _land;

    public ColumnModel(LandFixture land, WorldLayout layout, IBaseField field, int x, int z)
    {
        _land = land;
        Material = new MaterialId[layout.Height];
        Fluid = new MaterialId[layout.Height];
        Amount = new int[layout.Height];
        ColumnSample sample = default;
        field.SampleColumn(x, z, ref sample);
        for (int i = 0; i < layout.Height; i++)
        {
            Material[i] = field.MaterialAt(x, layout.MinY + i, z, in sample);
            Fluid[i] = field.FluidAt(x, layout.MinY + i, z, in sample);
            int rest = sample.Surface.Raw - (layout.MinY + i) * 256;
            Amount[i] = rest is > 0 and < 256 ? rest : 256;
        }

        Settle();
    }

    public void Set(int i, MaterialId material, MaterialId fluid, int amount)
    {
        Material[i] = material;
        Fluid[i] = fluid;
        Amount[i] = amount;
        Settle();
    }

    /// <summary>Only the open top of layered land has an amount below 256.</summary>
    public void Settle()
    {
        for (int i = 0; i < Amount.Length; i++)
        {
            bool covered = i + 1 < Amount.Length && !Material[i + 1].IsAir;
            if (Material[i].IsAir || covered || !_land.Layered(Material[i])) Amount[i] = 256;
        }
    }

    /// <summary>Height of the highest land above the bottom, 0 without land.</summary>
    public int Height()
    {
        for (int i = Amount.Length - 1; i >= 0; i--)
        {
            if (!Material[i].IsAir) return i * 256 + Amount[i];
        }

        return 0;
    }

    public void SetSurface(int top, MaterialId fill)
    {
        for (int i = 0; i < Amount.Length; i++)
        {
            int want = top - i * 256;
            if (Material[i].IsAir || Amount[i] <= want) continue;
            MaterialId rest = _land.Layered(Material[i]) ? Material[i] : fill;
            if (want > 0 && _land.Layered(rest)) (Material[i], Amount[i]) = (rest, want);
            else (Material[i], Fluid[i]) = (default, default);
        }

        while (!fill.IsAir && Height() is var height && height < top)
        {
            int i = height / 256;
            int amount = Math.Min(256, top - i * 256);
            if (height % 256 != 0)
            {
                Amount[i] = amount;
                continue;
            }

            if (amount < 256 && !_land.Layered(fill)) break;
            (Material[i], Fluid[i], Amount[i]) = (fill, default, amount);
        }

        Settle();
    }
}

public sealed class SurfaceTests
{
    private static readonly WorldLayout Layout = new(-16, 16);

    [Test]
    public void RandomEditsMatchASimpleModel() => PlayRandomly(1, 100_000, cached: false);

    [Test]
    public void RandomEditsMatchASimpleModelWithTheTerrainCache() => PlayRandomly(2, 20_000, cached: true);

    private static void PlayRandomly(int seed, int steps, bool cached)
    {
        const int size = 6; // columns 13..18 lie on both sides of a chunk border
        const int origin = 13;
        var land = new LandFixture();
        var field = new DuneField(land);
        var world = new VoxelWorld(Layout, land.Registry, field);
        using var jobs = new JobScheduler(2);
        if (cached)
        {
            TerrainCache cache = world.EnableTerrainCache(jobs, 16);
            for (int i = 0; i < 4; i++) cache.Request(i & 1, i >> 1);
            while (cache.ReadyCount < 4)
            {
                cache.Pump();
                System.Threading.Thread.Sleep(1);
            }
        }

        var random = new Random(seed);
        var models = new ColumnModel[size * size];
        var blocks = new Dictionary<Int3, BlockStateId>();
        for (int i = 0; i < models.Length; i++) models[i] = new ColumnModel(land, Layout, field, origin + i % size, origin + i / size);
        MaterialId[] materials = [default, land.Stone, land.Sand, land.Snow];
        var spans = new TerrainSpan[Layout.Height];
        var beforeBlock = new BlockStateId[Layout.Height];
        var edited = new List<(Int3 Bottom, int Count)>();
        world.ColumnEdited += (bottom, count) => edited.Add((bottom, count));
        world.CellEdited += cell => edited.Add((cell, 1));
        for (int step = 0; step < steps; step++)
        {
            int n = random.Next(models.Length);
            int x = origin + n % size;
            int z = origin + n / size;
            ColumnModel model = models[n];
            var before = (MaterialId[])model.Material.Clone();
            var beforeFluid = (MaterialId[])model.Fluid.Clone();
            var beforeAmount = (int[])model.Amount.Clone();
            for (int i = 0; i < Layout.Height; i++) beforeBlock[i] = blocks.GetValueOrDefault(new Int3(x, Layout.MinY + i, z));
            int at = random.Next(Layout.Height);
            var cell = new Int3(x, Layout.MinY + at, z);
            MaterialId material = materials[random.Next(materials.Length)];
            MaterialId fluid = random.Next(4) == 0 ? land.Water : default;
            byte part = (byte)random.Next(256);
            edited.Clear();
            int kind = random.Next(12);
            switch (kind)
            {
                case 0:
                    world.SetSpan(cell, material, fluid);
                    model.Set(at, material, fluid, 256);
                    break;
                case 1:
                    world.SetSpan(cell, material, fluid, part);
                    model.Set(at, material, fluid, part == 0 ? 256 : part);
                    break;
                case 2:
                    world.Excavate(cell);
                    blocks.Remove(cell);
                    model.Set(at, default, default, 256);
                    break;
                case 3:
                    world.Fill(cell, material);
                    blocks.Remove(cell);
                    model.Set(at, material, default, 256);
                    break;
                case 4:
                    BlockStateId block = random.Next(2) == 0 ? land.Plank : default;
                    world.SetBlock(cell, block);
                    if (block.IsNone) blocks.Remove(cell);
                    else blocks[cell] = block;
                    break;
                case 5:
                    int top = random.Next(at + 1, Layout.Height + 1);
                    world.SetColumn(x, z, [TerrainSpan.Make(Layout.MinY + at, Layout.MinY + top, material, fluid).WithFill(part)]);
                    for (int i = 0; i < Layout.Height; i++)
                    {
                        bool inside = i >= at && i < top;
                        (model.Material[i], model.Fluid[i]) = inside ? (material, fluid) : (default, default);
                        model.Amount[i] = i == top - 1 && part != 0 ? part : 256;
                    }

                    model.Settle();
                    break;
                case 6:
                    world.RevertColumn(x, z);
                    for (int i = 0; i < Layout.Height; i++) blocks.Remove(new Int3(x, Layout.MinY + i, z));
                    models[n] = model = new ColumnModel(land, Layout, field, x, z);
                    break;
                default:
                    int height = random.Next(3) switch
                    {
                        0 => random.Next(Layout.Height * 256 + 1),
                        1 => Math.Clamp(model.Height() + random.Next(-300, 300), 0, Layout.Height * 256),
                        _ => random.Next(Layout.Height + 1) * 256,
                    };
                    world.SetSurface(x, z, new Fixed(Layout.MinY * 256 + height), material);
                    model.SetSurface(height, material);
                    if (material != default && (height % 256 == 0 || land.Layered(material))) Assert.Equal(height, model.Height());
                    break;
            }

            string where = "seed " + seed + " step " + step + " kind " + kind;
            CheckColumn(world, model, blocks, x, z, spans, where);

            // The events name the changed cells: exactly those for a single cell, the range from first to last for a column.
            foreach ((Int3 bottom, _) in edited) Assert.True(bottom.X == x && bottom.Z == z, where + ": event for another column");
            for (int i = 0; i < Layout.Height; i++)
            {
                int y = Layout.MinY + i;
                bool changed = before[i] != model.Material[i] || beforeFluid[i] != model.Fluid[i] || beforeAmount[i] != model.Amount[i]
                    || beforeBlock[i] != blocks.GetValueOrDefault(new Int3(x, y, z));
                bool told = edited.Exists(e => y >= e.Bottom.Y && y < e.Bottom.Y + e.Count);
                bool end = kind < 5 || edited.Exists(e => y == e.Bottom.Y || y == e.Bottom.Y + e.Count - 1);
                Assert.True(changed ? told : !(told && end), where + ": y " + y + " changed " + changed + ", told " + told);
            }

            if (step % 20 == 0) CheckRayAndBoxes(world, models, blocks, land, random, origin, size, where);
            if (cached && step % 200 == 0) CheckCapture(world, where);
        }
    }

    private static void CheckColumn(VoxelWorld world, ColumnModel model, Dictionary<Int3, BlockStateId> blocks, int x, int z, TerrainSpan[] spans, string where)
    {
        for (int i = 0; i < Layout.Height; i++)
        {
            var cell = new Int3(x, Layout.MinY + i, z);
            CellInfo info = world.Cell(cell);
            byte fill = (byte)model.Amount[i];
            bool block = blocks.ContainsKey(cell);
            if (world.TerrainMaterial(cell) == model.Material[i] && info.Fluid == model.Fluid[i] && world.TerrainFill(cell) == fill
                && info.Fill == (block ? 0 : fill))
            {
                continue;
            }

            throw new AssertionException(where + ": " + cell + " is " + info + ", fill " + world.TerrainFill(cell) + ", expected " + model.Material[i]
                + " " + model.Fluid[i] + " fill " + fill);
        }

        int height = model.Height();
        Assert.Equal(height > 0, world.TryGetSurface(x, z, out Fixed top, out MaterialId material), where);
        if (height > 0)
        {
            Assert.Equal(height + Layout.MinY * 256, top.Raw, where);
            Assert.True(material == model.Material[(height - 1) / 256], where);
        }

        int count = world.CopySpans(x, z, spans);
        Assert.True(spans.AsSpan(0, count).SequenceEqual(world.ColumnSpans(x, z)), where);
        int next = Layout.MinY;
        foreach (TerrainSpan span in spans.AsSpan(0, count))
        {
            Assert.Equal(next, span.Bottom, where);
            next = span.Top;
            int last = span.Top - 1 - Layout.MinY;
            Assert.True(span.Material == model.Material[last] && span.Fluid == model.Fluid[last] && span.Fill == (byte)model.Amount[last], where);
        }

        Assert.Equal(Layout.MaxY, next, where);
        if (count > 1) Assert.Equal(-1, world.CopySpans(x, z, spans.AsSpan(0, count - 1)), where);
    }

    /// <summary>A ray hits the boxes of the model, and the collision boxes are the same ones.</summary>
    private static void CheckRayAndBoxes(VoxelWorld world, ColumnModel[] models, Dictionary<Int3, BlockStateId> blocks, LandFixture land,
        Random random, int origin, int size, string where)
    {
        var solids = new List<Aabb>();
        for (int n = 0; n < models.Length; n++)
        {
            double x = origin + n % size;
            double z = origin + n / size;
            for (int i = 0; i < Layout.Height; i++)
            {
                int y = Layout.MinY + i;
                bool block = blocks.ContainsKey(new Int3((int)x, y, (int)z));
                if (!block && models[n].Material[i].IsAir) continue;
                solids.Add(new Aabb(new Double3(x, y, z), new Double3(x + 1, y + (block ? 1 : models[n].Amount[i] / 256.0), z + 1)));
            }
        }

        var boxes = new List<Aabb>();
        world.CollectCollisionBoxes(new Aabb(new Double3(origin + 0.01, -100, origin + 0.01), new Double3(origin + size - 0.01, 100, origin + size - 0.01)), boxes);
        foreach (Aabb solid in solids)
        {
            var under = new Double3(solid.Min.X + 0.5, solid.Max.Y - 1 / 1024.0, solid.Min.Z + 0.5);
            var over = new Double3(under.X, solid.Max.Y + 1 / 1024.0, under.Z);
            Assert.True(Inside(boxes, under), where + ": no box at " + under);
            Assert.Equal(Inside(solids, over), Inside(boxes, over), where + ": box at " + over);
        }

        for (int i = 0; i < 4; i++)
        {
            Double3 from = RandomPoint(random, origin, size);
            Double3 to = RandomPoint(random, origin, size);
            Double3 way = to - from;
            double length = way.Length;
            double expected = double.PositiveInfinity;
            foreach (Aabb solid in solids) expected = Math.Min(expected, Enter(solid, from, way * (1 / length), length));
            RaycastHit hit = world.Raycast(from, way, length, MaterialFlags.Solid);
            Assert.Equal(!double.IsInfinity(expected), hit.Hit, where + ": ray " + from + " to " + to);
            if (!hit.Hit) continue;
            Assert.Near(expected, hit.Distance, 1e-6);
            Double3 point = from + way * (hit.Distance / length);
            Assert.True((hit.Point - point).Length < 1e-9, where + ": " + hit.Point + " is not " + point);
            if (hit.Normal == Int3.UnitY) Assert.Near(world.Cell(hit.Cell).Fill is var f && f != 0 ? hit.Cell.Y + f / 256.0 : hit.Cell.Y + 1, point.Y, 1e-6);
        }
    }

    private static Double3 RandomPoint(Random random, int origin, int size) => new(
        origin + 0.001 + random.NextDouble() * (size - 0.002),
        Layout.MinY + random.NextDouble() * Layout.Height,
        origin + 0.001 + random.NextDouble() * (size - 0.002));

    private static bool Inside(List<Aabb> boxes, Double3 p)
    {
        foreach (Aabb b in boxes)
        {
            if (p.X > b.Min.X && p.X < b.Max.X && p.Y > b.Min.Y && p.Y < b.Max.Y && p.Z > b.Min.Z && p.Z < b.Max.Z) return true;
        }

        return false;
    }

    private static double Enter(in Aabb box, Double3 from, Double3 way, double length)
    {
        double near = 0;
        double far = length;
        if (!Slab(from.X, way.X, box.Min.X, box.Max.X, ref near, ref far)) return double.PositiveInfinity;
        if (!Slab(from.Y, way.Y, box.Min.Y, box.Max.Y, ref near, ref far)) return double.PositiveInfinity;
        if (!Slab(from.Z, way.Z, box.Min.Z, box.Max.Z, ref near, ref far)) return double.PositiveInfinity;
        return near;
    }

    private static bool Slab(double from, double way, double min, double max, ref double near, ref double far)
    {
        double a = (min - from) / way;
        double b = (max - from) / way;
        near = Math.Max(near, Math.Min(a, b));
        far = Math.Min(far, Math.Max(a, b));
        return near < far;
    }

    private static void CheckCapture(VoxelWorld world, string where)
    {
        var column = new ColumnCells();
        var cells = new CellInfo[ColumnCells.SectionCells];
        for (int c = 0; c < 4; c++)
        {
            int cx = c & 1;
            int cz = c >> 1;
            Assert.True(world.TryCaptureColumn(cx, cz, column));
            for (int section = 0; section < Layout.SectionCount; section++)
            {
                column.ReadSection(section, cells);
                bool uniform = column.TryGetUniform(section, out CellInfo all);
                for (int i = 0; i < cells.Length; i++)
                {
                    var at = new Int3(cx * 16 + (i & 15), Layout.MinY + section * 16 + (i >> 8), cz * 16 + (i >> 4 & 15));
                    CellInfo expected = world.Cell(at);
                    Assert.True(expected == cells[i], where + ": captured " + at + " " + cells[i] + ", expected " + expected);
                    if (uniform) Assert.True(expected == all, where + ": uniform at " + at);
                }
            }
        }
    }

    /// <summary>A whole column written back counts as restored, and one that is natural already is not touched.</summary>
    [Test]
    public void SetColumnWithTheNaturalLandLeavesNoRecord()
    {
        var land = new LandFixture();
        var world = new VoxelWorld(Layout, land.Registry, new DuneField(land));
        int events = 0;
        world.ColumnEdited += (_, _) => events++;
        for (int column = 0; column < WorldLayout.ChunkColumns; column++)
        {
            int x = 32 + (column & 15);
            int z = column >> 4;
            var pos = new ChunkPos(2, 0);
            TerrainSpan[] natural = world.ColumnSpans(x, z);
            ulong stamp = world.CurrentStamp;
            int chunks = world.ChunkCount;
            world.SetColumn(x, z, natural);
            Assert.Equal((stamp, chunks, 0), (world.CurrentStamp, world.ChunkCount, events));

            world.SetSurface(x, z, new Fixed(-7 * 256 - 10), land.Sand);
            Assert.True(world.CaptureChunk(pos)!.HasOverlay(column));
            world.SetBlock(new Int3(x, 14, z), land.Plank);
            events = 0;
            world.SetColumn(x, z, natural);
            Assert.Equal(1, events);
            Assert.False(world.CaptureChunk(pos)!.HasOverlay(column));
            Assert.True(world.ColumnSpans(x, z).AsSpan().SequenceEqual(natural));
            Assert.Equal(land.Plank, world.Cell(new Int3(x, 14, z)).Block, "blocks are no land");

            // Without the air above it is the same land.
            world.SetColumn(x, z, default);
            Assert.True(world.CaptureChunk(pos)!.HasOverlay(column));
            world.SetColumn(x, z, Array.FindAll(natural, s => !s.Material.IsAir || !s.Fluid.IsAir));
            Assert.False(world.CaptureChunk(pos)!.HasOverlay(column));
            events = 0;
        }

        TerrainSpan[] two = [TerrainSpan.Make(0, 2, land.Stone, default), TerrainSpan.Make(-3, 0, land.Stone, default)];
        Assert.Throws<ArgumentException>(() => world.SetColumn(0, 0, two));
    }

    [Test]
    public void ARestoredColumnHasNoRecord()
    {
        var land = new LandFixture();
        var world = new VoxelWorld(Layout, land.Registry, new DuneField(land));
        int sand = 0;
        for (int x = 0; x < 16; x++)
        {
            Assert.True(world.TryGetSurface(x, 0, out Fixed top, out MaterialId material));
            if (material != land.Sand) continue;
            sand++;
            TerrainSpan[] natural = world.ColumnSpans(x, 0);
            world.SetSurface(x, 0, new Fixed(top.Raw - 100), land.Sand);
            Assert.True(world.CaptureChunk(new ChunkPos(0, 0))!.HasOverlay(x));
            world.SetSurface(x, 0, top, land.Sand);
            Assert.True(world.ColumnSpans(x, 0).AsSpan().SequenceEqual(natural));
            Assert.False(world.CaptureChunk(new ChunkPos(0, 0))!.HasOverlay(x));

            // Also when the last edit was another one, and then without an event: no cell changes.
            world.SetSpan(new Int3(x, 12, 0), land.Stone, default);
            world.SetSpan(new Int3(x, 12, 0), default, default);
            Assert.True(world.CaptureChunk(new ChunkPos(0, 0))!.HasOverlay(x));
            ulong stamp = world.CurrentStamp;
            world.SetSurface(x, 0, top, land.Sand);
            Assert.False(world.CaptureChunk(new ChunkPos(0, 0))!.HasOverlay(x));
            Assert.Equal(stamp + 1, world.CurrentStamp);
            world.SetSurface(x, 0, top, land.Sand);
            Assert.Equal(stamp + 1, world.CurrentStamp);
        }

        Assert.True(sand > 2);
    }

    [Test]
    public void SurfaceRangeAndBadArguments()
    {
        var land = new LandFixture();
        var world = new VoxelWorld(Layout, land.Registry, new DuneField(land));
        int low = int.MaxValue;
        int high = int.MinValue;
        for (int x = -20; x <= 20; x++)
        {
            for (int z = -3; z <= 5; z++)
            {
                Assert.True(world.TryGetSurface(x, z, out Fixed top, out _));
                low = Math.Min(low, top.Raw);
                high = Math.Max(high, top.Raw);
            }
        }

        Assert.True(world.TryGetSurfaceRange(-20, -3, 20, 5, out Fixed lowest, out Fixed highest));
        Assert.Equal(low, lowest.Raw);
        Assert.Equal(high, highest.Raw);
        world.SetColumn(3, 3, default);
        Assert.False(world.TryGetSurface(3, 3, out _, out _));
        Assert.False(world.TryGetSurfaceRange(-20, -3, 20, 5, out _, out _));
        Assert.Throws<ArgumentException>(() => world.TryGetSurfaceRange(1, 0, 0, 0, out _, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => world.SetSurface(0, 0, new Fixed(16 * 256 + 1), land.Sand));
        Assert.Throws<ArgumentOutOfRangeException>(() => world.SetSurface(0, 0, new Fixed(-16 * 256 - 1), land.Sand));
        Assert.Throws<ArgumentException>(() => world.SetSurface(0, 0, default, new MaterialId(99)));
        world.SetSurface(0, 0, new Fixed(16 * 256), land.Sand);
        Assert.True(world.TryGetSurface(0, 0, out Fixed full, out _));
        Assert.Equal(16 * 256, full.Raw);
        world.SetSurface(0, 0, new Fixed(-16 * 256), land.Sand);
        Assert.False(world.TryGetSurface(0, 0, out _, out _));
    }

    [Test]
    public void ARayHitsFluidAboveLandInTheSameCellFirst()
    {
        var land = new LandFixture();
        var world = new VoxelWorld(Layout, land.Registry, new FlatField(default, land.Stone));
        world.SetSpan(new Int3(0, 0, 0), land.Sand, land.Water, 128);
        var down = new Double3(0, -1, 0);
        var from = new Double3(0.5, 3, 0.5);
        RaycastHit wet = world.Raycast(from, down, 10, MaterialFlags.Solid | MaterialFlags.Fluid);
        Assert.True(wet.Material == land.Water);
        Assert.Near(2, wet.Distance, 1e-9);
        RaycastHit dry = world.Raycast(from, down, 10, MaterialFlags.Solid);
        Assert.True(dry.Material == land.Sand && dry.Normal == Int3.UnitY);
        Assert.Near(2.5, dry.Distance, 1e-9);
        Assert.False(world.Raycast(from, down, 2.4, MaterialFlags.Solid).Hit);
        Assert.False(world.Raycast(new Double3(-3, 0.6, 0.5), new Double3(1, 0, 0), 10, MaterialFlags.Solid).Hit);
        Assert.True(world.Raycast(new Double3(0.5, 0.4, 0.5), down, 1, MaterialFlags.Solid).Distance == 0);

        // An object fills its cell.
        world.AddObject(new Int3(0, 0, 0), 5);
        Assert.Near(2, world.Raycast(from, down, 10, MaterialFlags.Solid).Distance, 1e-9);
    }
}

using System;
using System.Diagnostics;
using System.Threading;
using RedStrata.Core.Determinism;
using RedStrata.Core.Jobs;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World.Voxels;

namespace RedStrata.World.Tests;

/// <summary>
/// Terrain with every section shape: uniform rock, dense rock and air, dense material with and without fluid, and
/// uniform air with dense fluid.
/// </summary>
internal sealed class BandedField(int minY, int height, ulong seed) : IBaseField
{
    public GeneratorKey Key => new("test.banded", 1);

    public void SampleColumn(int x, int z, ref ColumnSample sample) => sample.Clear();

    public MaterialId MaterialAt(int x, int y, int z, in ColumnSample sample)
    {
        int section = (y - minY) / 16;
        return (section % 5) switch
        {
            0 => new MaterialId(1),
            1 or 2 => new MaterialId((ushort)(Roll(x, y, z) % 3)),
            _ => MaterialId.Air,
        };
    }

    public MaterialId FluidAt(int x, int y, int z, in ColumnSample sample)
    {
        int section = (y - minY) / 16;
        bool wet = (section % 5 is 2 or 3) && y - minY < height && Roll(z, y, x) % 4 == 0;
        return wet ? new MaterialId(3) : MaterialId.Air;
    }

    private ulong Roll(int x, int y, int z) => Hash64.Mix(Hash64.Mix(Hash64.Mix(seed, x), y), z) >> 16;
}

/// <summary>A world with a ready terrain cache plus random edits of every layer.</summary>
internal sealed class CaptureWorld : IDisposable
{
    public const int BlockStates = 300;

    private readonly JobScheduler _jobs = new(2);

    public CaptureWorld(WorldLayout layout, Func<IBaseField>? field = null, ulong seed = 1)
    {
        var registry = new MaterialRegistry();
        for (int i = 1; i <= 4; i++)
        {
            registry.RegisterMaterial("test:m" + i, MaterialFlags.Solid);
        }

        for (int i = 0; i < BlockStates; i++)
        {
            registry.RegisterBlockState("test:b" + i, new MaterialId((ushort)(1 + i % 4)));
        }

        registry.Freeze();
        World = new VoxelWorld(layout, registry, field?.Invoke() ?? new BandedField(layout.MinY, layout.Height, seed));
        World.EnableTerrainCache(_jobs, 64);
    }

    public VoxelWorld World { get; }

    public void Ready(int cx, int cz)
    {
        TerrainCache cache = World.Terrain!;
        Assert.True(cache.Request(cx, cz));
        var clock = Stopwatch.StartNew();
        while (!cache.IsReady(cx, cz))
        {
            cache.Pump();
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), "terrain cache timed out");
            Thread.Sleep(1);
        }
    }

    public ColumnCells Capture(int cx, int cz)
    {
        var cells = new ColumnCells();
        Assert.True(World.TryCaptureColumn(cx, cz, cells));
        return cells;
    }

    public void Edit(Random random, int cx, int cz, int count, int states = BlockStates)
    {
        WorldLayout layout = World.Layout;
        for (int i = 0; i < count; i++)
        {
            int x = cx * 16 + random.Next(16);
            int z = cz * 16 + random.Next(16);
            var cell = new Int3(x, random.Next(layout.MinY, layout.MaxY), z);
            var material = new MaterialId((ushort)random.Next(5));
            var fluid = new MaterialId((ushort)(random.Next(4) == 0 ? 3 : 0));
            switch (random.Next(12))
            {
                case 0:
                    World.SetSpan(cell, material, fluid);
                    break;
                case 1:
                    int bottom = random.Next(layout.MinY, layout.MaxY);
                    int top = random.Next(bottom + 1, layout.MaxY + 1);
                    World.SetColumn(x, z, new[] { TerrainSpan.Make(bottom, top, material, fluid) });
                    break;
                case 2:
                    World.SetColumn(x, z, default);
                    break;
                case 3:
                    if (random.Next(4) == 0)
                    {
                        World.RevertColumn(x, z);
                    }

                    break;
                case 4:
                case 5:
                    World.AddObject(cell, random.Next(1, 1000));
                    break;
                case 6:
                    int entity = World.Cell(cell).ObjectId;
                    if (entity != 0)
                    {
                        World.RemoveObject(cell, entity);
                    }

                    break;
                case 7:
                    World.SetBlock(cell, default);
                    break;
                default:
                    World.SetBlock(cell, new BlockStateId((ushort)random.Next(1, states + 1)));
                    break;
            }
        }
    }

    /// <summary>Every cell of the chunk through <see cref="VoxelWorld.Cell"/>, section by section.</summary>
    public CellInfo[][] Snapshot(int cx, int cz)
    {
        WorldLayout layout = World.Layout;
        var sections = new CellInfo[layout.SectionCount + 2][];
        for (int s = -1; s <= layout.SectionCount; s++)
        {
            var cells = new CellInfo[ColumnCells.SectionCells];
            for (int i = 0; i < cells.Length; i++)
            {
                cells[i] = World.Cell(new Int3(cx * 16 + (i & 15), layout.MinY + s * 16 + (i >> 8), cz * 16 + ((i >> 4) & 15)));
            }

            sections[s + 1] = cells;
        }

        return sections;
    }

    /// <summary>Compares every section, including one below and one above the layout; returns the uniform claims.</summary>
    public static int AssertMatches(CellInfo[][] expected, ColumnCells captured)
    {
        var cells = new CellInfo[ColumnCells.SectionCells];
        int uniform = 0;
        for (int s = -1; s < expected.Length - 1; s++)
        {
            CellInfo[] want = expected[s + 1];
            Array.Fill(cells, new CellInfo(new MaterialId(999), default, default, -1));
            captured.ReadSection(s, cells);
            for (int i = 0; i < cells.Length; i++)
            {
                if (cells[i] != want[i])
                {
                    Assert.Equal(want[i], cells[i], "section " + s + " index " + i);
                }
            }

            if (captured.TryGetUniform(s, out CellInfo all))
            {
                uniform++;
                for (int i = 0; i < want.Length; i++)
                {
                    if (want[i] != all)
                    {
                        Assert.Equal(want[i], all, "uniform claim, section " + s + " index " + i);
                    }
                }
            }
        }

        return uniform;
    }

    public void Dispose()
    {
        World.Terrain!.Dispose();
        _jobs.Dispose();
    }
}

public sealed class ColumnCellsTests
{
    private static readonly WorldLayout Tall = new(-64, 192);

    [Test]
    public void ColumnCellsMatchPlainTerrain()
    {
        using var w = new CaptureWorld(Tall);
        w.Ready(-3, 5);
        ColumnCells captured = w.Capture(-3, 5);

        Assert.Equal(-3, captured.ChunkX);
        Assert.Equal(5, captured.ChunkZ);
        Assert.True(CaptureWorld.AssertMatches(w.Snapshot(-3, 5), captured) > 2);
        Assert.True(captured.TryGetUniform(0, out CellInfo rock));
        Assert.Equal(new MaterialId(1), rock.Material);
        Assert.False(captured.TryGetUniform(1, out _));
        Assert.Equal(0L, captured.RetainedBytes);
    }

    [Test]
    public void ColumnCellsMatchCellOnRandomLayoutsAndEdits()
    {
        var random = new Random(1234);
        for (int round = 0; round < 12; round++)
        {
            int minY = random.Next(-8, 5) * 16;
            var layout = new WorldLayout(minY, minY + random.Next(1, 11) * 16);
            using var w = new CaptureWorld(layout, seed: (ulong)round);
            int cx = random.Next(-4, 4);
            int cz = random.Next(-4, 4);
            w.Ready(cx, cz);

            // Few states keep narrow palettes; many force 16-bit indices.
            int states = round % 3 == 0 ? 2 : round % 3 == 1 ? 12 : CaptureWorld.BlockStates;
            w.Edit(random, cx, cz, round % 4 == 0 ? 20 : 2500, states);
            CaptureWorld.AssertMatches(w.Snapshot(cx, cz), w.Capture(cx, cz));
        }
    }

    [Test]
    public void ColumnCellsMatchWithDenseBlockSections()
    {
        var layout = new WorldLayout(0, 64);
        using var w = new CaptureWorld(layout);
        w.Ready(0, 0);
        for (int i = 0; i < ColumnCells.SectionCells; i++)
        {
            var at = new Int3(i & 15, i >> 8, (i >> 4) & 15);
            w.World.SetBlock(at, new BlockStateId((ushort)(1 + i % CaptureWorld.BlockStates))); // 16 bits
            w.World.SetBlock(at + new Int3(0, 16, 0), new BlockStateId((ushort)(1 + i % 200))); // 8 bits
            w.World.SetBlock(at + new Int3(0, 32, 0), new BlockStateId(1)); // 1 bit
        }

        // A section whose blocks were all removed keeps its indices but holds no block.
        w.World.SetBlock(new Int3(1, 50, 1), new BlockStateId(7));
        w.World.SetBlock(new Int3(1, 50, 1), default);

        CaptureWorld.AssertMatches(w.Snapshot(0, 0), w.Capture(0, 0));
    }

    [Test]
    public void ColumnCellsUniformSeesThroughOverlayColumns()
    {
        using var w = new CaptureWorld(Tall);
        w.Ready(0, 0);
        w.World.SetSpan(new Int3(4, -60, 4), default, default); // a hole in the rock of section 0
        ColumnCells captured = w.Capture(0, 0);

        Assert.False(captured.TryGetUniform(0, out _));
        Assert.True(captured.TryGetUniform(5, out CellInfo rock)); // one span of the overlaid column covers it
        Assert.Equal(new MaterialId(1), rock.Material);
        Assert.True(captured.TryGetUniform(4, out CellInfo air));
        Assert.Equal(default(CellInfo), air);
        CaptureWorld.AssertMatches(w.Snapshot(0, 0), captured);
    }

    [Test]
    public void ColumnCellsStayUnchangedAfterLaterEdits()
    {
        using var w = new CaptureWorld(Tall);
        var random = new Random(7);
        w.Ready(1, 1);
        w.Edit(random, 1, 1, 1500);
        ColumnCells captured = w.Capture(1, 1);
        CellInfo[][] before = w.Snapshot(1, 1);

        w.Edit(random, 1, 1, 3000);
        w.World.UnloadChunk(new ChunkPos(1, 1));
        w.World.Terrain!.Release(1, 1);

        CaptureWorld.AssertMatches(before, captured);
    }

    [Test]
    public void ColumnCellsReuseLeavesNothingBehind()
    {
        using var w = new CaptureWorld(Tall);
        var random = new Random(9);
        var cells = new ColumnCells();
        w.Ready(0, 0);
        w.Ready(1, 0);
        w.Ready(2, 0);
        w.Edit(random, 0, 0, 3000);
        w.Edit(random, 2, 0, 5);

        foreach (int cx in new[] { 0, 1, 2, 0, 2, 1 })
        {
            Assert.True(w.World.TryCaptureColumn(cx, 0, cells));
            Assert.Equal(cx, cells.ChunkX);
            CaptureWorld.AssertMatches(w.Snapshot(cx, 0), cells);
        }

        // Another world with a shorter layout, through the same buffers.
        using var low = new CaptureWorld(new WorldLayout(16, 48), seed: 5);
        low.Ready(0, 0);
        low.Edit(random, 0, 0, 200);
        Assert.True(low.World.TryCaptureColumn(0, 0, cells));
        CaptureWorld.AssertMatches(low.Snapshot(0, 0), cells);
    }

    [Test]
    public void ColumnCellsCaptureFailsWithoutReadyTerrain()
    {
        var f = new VoxelFixture();
        VoxelWorld bare = f.NewWorld(Fixed.FromCells(10));
        var cells = new ColumnCells();
        Assert.False(bare.TryCaptureColumn(0, 0, cells));

        using var w = new CaptureWorld(Tall);
        w.Ready(0, 0);
        Assert.True(w.World.TryCaptureColumn(0, 0, cells));
        w.World.SetBlock(new Int3(40, 0, 40), new BlockStateId(1)); // edits do not make a column ready
        Assert.False(w.World.TryCaptureColumn(2, 2, cells));

        Assert.False(cells.TryGetUniform(0, out _));
        Assert.Throws<InvalidOperationException>(() => cells.ReadSection(0, new CellInfo[ColumnCells.SectionCells]));
        Assert.Throws<ArgumentException>(() => w.Capture(0, 0).ReadSection(0, new CellInfo[16]));
        Assert.Throws<ArgumentNullException>(() => w.World.TryCaptureColumn(0, 0, null!));
    }

    [Test]
    public void ColumnCellsDropUnusuallyLargeBuffers()
    {
        using var w = new CaptureWorld(Tall);
        w.Ready(0, 0);
        w.Ready(1, 0);
        var spans = new TerrainSpan[64];
        for (int i = 0; i < spans.Length; i++)
        {
            spans[i] = TerrainSpan.Make(-64 + i * 4, -64 + i * 4 + 2, new MaterialId(1), default);
        }

        for (int column = 0; column < 256; column++)
        {
            w.World.SetColumn(column & 15, column >> 4, spans);
            for (int y = 0; y < 20; y++)
            {
                w.World.AddObject(new Int3(column & 15, y, column >> 4), 1 + y);
            }
        }

        ColumnCells cells = w.Capture(0, 0);
        CaptureWorld.AssertMatches(w.Snapshot(0, 0), cells);
        long large = cells.RetainedBytes;
        Assert.True(large > 256 * 64 * sizeof(ulong));

        Assert.True(w.World.TryCaptureColumn(1, 0, cells));
        Assert.True(cells.RetainedBytes < 8 * 1024, "retained " + cells.RetainedBytes);
        CaptureWorld.AssertMatches(w.Snapshot(1, 0), cells);
    }

    [Test]
    public void ColumnCellsWarmCaptureAndReadAllocateNothing()
    {
        using var w = new CaptureWorld(Tall);
        var random = new Random(3);
        w.Ready(0, 0);
        w.Ready(1, 0);
        w.Edit(random, 0, 0, 2000);
        var cells = new ColumnCells();
        var section = new CellInfo[ColumnCells.SectionCells];

        void Round()
        {
            for (int cx = 0; cx < 2; cx++)
            {
                Assert.True(w.World.TryCaptureColumn(cx, 0, cells));
                for (int s = 0; s < Tall.SectionCount; s++)
                {
                    cells.TryGetUniform(s, out _);
                    cells.ReadSection(s, section);
                }
            }
        }

        using NoGcScope noGc = NoGcScope.Enter();
        Round();
        Round();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++)
        {
            Round();
        }

        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Test]
    public void ColumnCellsReadOnAnotherThreadWhileOwnerEdits()
    {
        using var w = new CaptureWorld(Tall);
        var random = new Random(11);
        w.Ready(0, 0);
        w.Edit(random, 0, 0, 3000);
        ColumnCells captured = w.Capture(0, 0);
        CellInfo[][] expected = w.Snapshot(0, 0);

        Exception? failure = null;
        var reader = new Thread(() =>
        {
            try
            {
                for (int i = 0; i < 40; i++)
                {
                    CaptureWorld.AssertMatches(expected, captured);
                }
            }
            catch (Exception e)
            {
                failure = e;
            }
        });
        reader.Start();
        do
        {
            w.Edit(random, 0, 0, 200);
        }
        while (reader.IsAlive);

        reader.Join();
        Assert.Null(failure);
    }

    [Test(Category = "slow")]
    public void ColumnCellsTimings()
    {
        Measure("plain terrain", _ => { });
        Measure("some edits", w =>
        {
            var random = new Random(5);
            w.Edit(random, 0, 0, 400, states: 8);
        });
        Measure("full of blocks", w =>
        {
            for (int i = 0; i < 256 * 256; i++)
            {
                var at = new Int3(i & 15, -64 + (i >> 8), (i >> 4) & 15);
                w.World.SetBlock(at, new BlockStateId((ushort)(1 + (i * 7 % 12))));
            }
        });
    }

    private static void Measure(string name, Action<CaptureWorld> prepare)
    {
        using var w = new CaptureWorld(Tall, () => GenerationSupport.BuildHills(42));
        w.Ready(0, 0);
        prepare(w);
        var cells = new ColumnCells();
        var section = new CellInfo[ColumnCells.SectionCells];
        const int captures = 2000;
        const int reads = 200;
        int count = Tall.SectionCount;
        double captureUs = double.MaxValue;
        double readNs = double.MaxValue;
        double cellNs = double.MaxValue;
        long check = 0;

        // Give tiered compilation time to replace the first, unoptimized code before anything is timed.
        for (int warm = 0; warm < 4; warm++)
        {
            for (int i = 0; i < 200; i++)
            {
                Assert.True(w.World.TryCaptureColumn(0, 0, cells));
                cells.ReadSection(i % count, section);
                check += w.World.Cell(new Int3(i & 15, i, i & 15)).Material.Value;
            }

            Thread.Sleep(150);
        }

        for (int round = 0; round < 6; round++)
        {
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < captures; i++)
            {
                Assert.True(w.World.TryCaptureColumn(0, 0, cells));
            }

            captureUs = Math.Min(captureUs, clock.Elapsed.TotalMicroseconds / captures);

            clock.Restart();
            for (int i = 0; i < reads; i++)
            {
                for (int s = 0; s < count; s++)
                {
                    cells.ReadSection(s, section);
                    check += section[i].Material.Value;
                }
            }

            readNs = Math.Min(readNs, clock.Elapsed.TotalNanoseconds / (reads * count * (double)section.Length));

            clock.Restart();
            for (int i = 0; i < count * section.Length; i++)
            {
                check += w.World.Cell(new Int3(i & 15, Tall.MinY + (i >> 8), (i >> 4) & 15)).Material.Value;
            }

            cellNs = Math.Min(cellNs, clock.Elapsed.TotalNanoseconds / (count * (double)section.Length));
        }

        int uniform = 0;
        for (int s = 0; s < count; s++)
        {
            uniform += cells.TryGetUniform(s, out _) ? 1 : 0;
        }

        Console.WriteLine($"  ColumnCells {name}: capture {captureUs:F2} us, read {readNs:F2} ns/cell, "
            + $"Cell {cellNs:F1} ns/cell, {uniform}/{count} uniform, {cells.RetainedBytes} bytes kept (check {check})");
    }
}

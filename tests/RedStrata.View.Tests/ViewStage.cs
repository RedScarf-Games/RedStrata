using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Jobs;
using RedStrata.Core.Mathematics;
using RedStrata.Lighting;
using RedStrata.Meshing;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.View.Tests;

/// <summary>Remembers the shown meshes instead of drawing them.</summary>
internal sealed class FakeSink : ISectionSink
{
    public Dictionary<SectionPos, (byte[] Opaque, byte[] Translucent, byte[] Surface)> Shown { get; } = new();

    /// <summary>Uploads per section since the last clear.</summary>
    public Dictionary<SectionPos, int> Sets { get; } = new();

    public bool Disposed { get; private set; }

    public Action? Setting { get; set; }

    public int SetCount { get; private set; }

    public int ResetCount { get; private set; }

    /// <summary>What a new graphics context does.</summary>
    public void Lose()
    {
        ResetCount++;
        Shown.Clear();
        Sets.Clear();
    }

    public void Set(SectionPos section, MeshBuffer mesh)
    {
        Assert.False(Disposed);
        Setting?.Invoke();
        SetCount++;
        Shown[section] = (mesh.Opaque.ToArray(), mesh.Translucent.ToArray(), mesh.Surface.Bytes.ToArray());
        Sets[section] = Sets.GetValueOrDefault(section) + 1;
    }

    public void Remove(SectionPos section) => Assert.True(Shown.Remove(section), "removed what is not shown");

    public void Dispose()
    {
        Assert.False(Disposed);
        Disposed = true;
        Shown.Clear();
    }
}

/// <summary>Real meshes, with hooks before the main thread reads a section and before a worker builds it.</summary>
internal sealed class HookedBuilder(ISectionBuilder inner) : ISectionBuilder
{
    public Action<SectionPos>? Gathering { get; set; }

    public volatile Action<SectionPos>? Building;

    public ISectionBuild CreateBuild() => new Hooked(this, inner.CreateBuild());

    /// <summary>Every section goes through a worker, also those without anything to draw.</summary>
    public bool BuildAll { get; set; }

    public bool IsEmpty(SectionPos section) => !BuildAll && inner.IsEmpty(section);

    public void EndUpdate() => inner.EndUpdate();

    private sealed class Hooked(HookedBuilder owner, ISectionBuild inner) : ISectionBuild
    {
        private SectionPos _section;

        public MeshBuffer Mesh => inner.Mesh;

        public void Gather(SectionPos section)
        {
            _section = section;
            owner.Gathering?.Invoke(section);
            inner.Gather(section);
        }

        public void Build()
        {
            owner.Building?.Invoke(_section);
            inner.Build();
        }

        public void Release() => inner.Release();
    }
}

internal sealed class ManualTime : TimeProvider
{
    public long Seconds { get; set; } = 100;

    public override long TimestampFrequency => 1;

    public override long GetTimestamp() => Seconds;
}

internal sealed class ListLog : ILogSink
{
    public ConcurrentQueue<(LogLevel Level, string Text)> Lines { get; } = new();

    public void Write(LogLevel level, string category, string message, Exception? error) => Lines.Enqueue((level, message));
}

/// <summary>Bumpy ground with a pond level and tunnels. Stepped ground has heights between the cells, rolling ground also is not steep.</summary>
internal sealed class Ground(MaterialId soil, MaterialId rock, MaterialId water, bool stepped = false, bool rolling = false) : IBaseField
{
    /// <summary>Called on workers before each column.</summary>
    public volatile Action<int, int>? Sampling;

    public GeneratorKey Key => new("test:ground", 1);

    public void SampleColumn(int x, int z, ref ColumnSample sample)
    {
        Sampling?.Invoke(x, z);
        sample.Clear();
        sample.Surface = rolling ? Rolling(x, z) : new Fixed((HeightAt(x, z) * Fixed.UnitsPerMetre) - (stepped ? ((x * 5) + (z * 11)) & 0xE0 : 0));
        sample.FluidSurface = Fixed.FromCells(6);
        if ((x & 31) < 4)
        {
            sample.AddCavity(-10, -6);
        }
    }

    public MaterialId MaterialAt(int x, int y, int z, in ColumnSample sample) =>
        y >= HeightAt(x, z) || sample.InCavity(y) ? default : y >= HeightAt(x, z) - 2 ? soil : rock;

    public MaterialId FluidAt(int x, int y, int z, in ColumnSample sample) =>
        y >= HeightAt(x, z) && y < 6 ? water : default;

    private static Fixed Rolling(int x, int z) => new(1200 + (Math.Abs((x & 31) - 16) * 50) + (Math.Abs((z & 15) - 8) * 70) + (((x * 7) ^ (z * 3)) & 15));

    private int HeightAt(int x, int z) => rolling ? Rolling(x, z).CeilCell : 4 + (((x * 7) ^ (z * 3)) & 3) + ((x >> 3) & 3);
}

/// <summary>What the meshers make of the world as it is, read cell by cell.</summary>
internal sealed class ExpectedMeshes(VoxelWorld world, BlockLooks looks, VoxelLightField? light)
{
    private readonly SectionMesher _mesher = new(world, ViewStage.Layout, looks.Appearance, light, world.Materials);
    private readonly SectionInput _input = new();
    private readonly SteppedMesher _surface = new();

    public MeshBuffer Mesh { get; } = new();

    public void Build(SectionPos at)
    {
        _mesher.Gather(at.Cx, at.Sy, at.Cz, _input);
        _mesher.BuildFromInput(_input, Mesh);
        _surface.Build(new SurfaceInput(_input), Mesh.Surface);
    }
}

/// <summary>A small world with workers, a view without GL and everything a test needs to look at it.</summary>
internal sealed class ViewStage : IDisposable
{
    public static readonly WorldLayout Layout = new(-32, 32);

    /// <summary>
    /// The registry of a world that holds a material and a block state, the latter of material 1, which the game has removed.
    /// Otherwise only opening a stored world makes one.
    /// </summary>
    public static MaterialRegistry WithRemovedContent(MaterialRegistry game) =>
        (MaterialRegistry)typeof(MaterialRegistry).GetMethod("WithMissing", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(game, [new List<MaterialDef> { new("t:gone", MaterialFlags.None) }, new List<(string, MaterialId)> { ("t:sign", new MaterialId(1)) }])!;

    private ColumnStreamer? _streamer;

    public ViewStage(bool terrain = true, int capacity = 2048, int workers = 3, bool stepped = false, bool steppedRock = false, bool smooth = false)
    {
        Materials = new MaterialRegistry();
        Soil = Materials.RegisterMaterial("t:soil", MaterialFlags.Solid | MaterialFlags.Collision |
            (smooth ? MaterialFlags.Layered | MaterialFlags.Smooth : stepped ? MaterialFlags.Layered : MaterialFlags.Opaque));
        Rock = Materials.RegisterMaterial("t:rock", MaterialFlags.Solid | MaterialFlags.Collision | (steppedRock ? MaterialFlags.Layered : MaterialFlags.Opaque));
        Water = Materials.RegisterMaterial("t:water", MaterialFlags.Fluid);
        Glass = Materials.RegisterMaterial("t:glass", MaterialFlags.Solid | MaterialFlags.Collision);
        Loam = Materials.RegisterMaterial("t:loam", MaterialFlags.Solid | MaterialFlags.Layered | MaterialFlags.Collision);
        Field = new Ground(Soil, Rock, Water, stepped, smooth);
        Jobs = new JobScheduler(workers);
        Voxels = new VoxelWorld(Layout, Materials, Field);
        if (terrain)
        {
            Voxels.EnableTerrainCache(Jobs, capacity);
        }

        Looks = BlockLooks.FromColors(Materials, [0, 0x5CA840, 0x8C8C91, 0x3060C0, 0xE0F0FF, 0x806040]);
        Dark = new BlockLooks(Looks.Appearance);
        MaterialId lamp = Glass;
        Lamps = new BlockLooks(Looks.Appearance, (in CellInfo c) => c.Material == lamp ? new LightProps(14, 0) : Looks.Light!(in c));
        MaxRadius = Math.Min(6, ((int)Math.Sqrt(capacity) - 5) / 2);
        Options = new WorldViewOptions
        {
            UnloadMargin = 1, LightMs = 10, GatherMs = 10, Logger = new Logger(Log, "view"),
        };
    }

    public MaterialRegistry Materials { get; }

    public MaterialId Soil { get; }

    public MaterialId Rock { get; }

    public MaterialId Water { get; }

    public MaterialId Glass { get; }

    /// <summary>Land with heights between the cells.</summary>
    public MaterialId Loam { get; }

    public Ground Field { get; }

    public JobScheduler Jobs { get; }

    public VoxelWorld Voxels { get; }

    /// <summary>With built-in light.</summary>
    public BlockLooks Looks { get; }

    /// <summary>Without light, so that an edit changes only the sections it touches.</summary>
    public BlockLooks Dark { get; }

    /// <summary>With built-in light where glass shines.</summary>
    public BlockLooks Lamps { get; }

    public WorldViewOptions Options { get; set; }

    public int MaxRadius { get; }

    /// <summary>Radius of the streamer when it is made.</summary>
    public int Radius { get; set; } = 2;

    /// <summary>Made on first use.</summary>
    public ColumnStreamer Streamer =>
        _streamer ??= new ColumnStreamer(Voxels, Jobs, (x, z) => Ready(x, z), MaxRadius, new Logger(Log, "columns")) { Radius = Radius };

    public Func<int, int, bool> Ready { get; set; } = (_, _) => true;

    public ListLog Log { get; } = new();

    public ManualTime Time { get; } = new();

    public FakeSink Sink { get; private set; } = new();

    public HookedBuilder Builder { get; private set; } = null!;

    public WorldView View { get; private set; } = null!;

    public Double3 Eye { get; set; } = new(8, 10, 8);

    public WorldView Open(BlockLooks looks)
    {
        Sink = new FakeSink();

        // The builder needs the light field of the view, which does not exist yet.
        var late = new LateBuilder();
        Builder = new HookedBuilder(late);
        View = new WorldView(Sink, Streamer, looks, Options, Builder, Time);
        late.Inner = new CubeSectionBuilder(Voxels, looks, View.Light);
        return View;
    }

    /// <summary>One frame with the viewer at a place.</summary>
    public void Step(Double3 eye)
    {
        Streamer.SetFocus([eye]);
        View.Update(eye);
    }

    /// <summary>Updates until <paramref name="done"/>, at most a minute.</summary>
    public void Until(Func<bool> done, string what = "complete")
    {
        long start = Stopwatch.GetTimestamp();
        while (!done())
        {
            Assert.True(Stopwatch.GetElapsedTime(start).TotalSeconds < 60,
                $"not {what}: {View.ResidentCount} shown, {View.QueueLength} queued, {View.InFlight} in flight");
            Step(Eye);
            Thread.Yield();
        }
    }

    /// <summary>Updates at least once, because only that takes notice of the eye and the light.</summary>
    public void Complete()
    {
        Step(Eye);
        Until(() => View.IsComplete);
    }

    /// <summary>Some updates in a state that should not change.</summary>
    public void Idle(int updates = 12)
    {
        for (int i = 0; i < updates; i++)
        {
            Step(Eye);
            Thread.Sleep(1);
        }
    }

    public IEnumerable<SectionPos> SectionsInRadius()
    {
        (int cx, int cz) = ((int)Math.Floor(Eye.X / 16), (int)Math.Floor(Eye.Z / 16));
        for (int z = cz - Streamer.Radius; z <= cz + Streamer.Radius; z++)
        {
            for (int x = cx - Streamer.Radius; x <= cx + Streamer.Radius; x++)
            {
                for (int y = -2; y < 2; y++)
                {
                    yield return new SectionPos(x, y, z);
                }
            }
        }
    }

    /// <summary>
    /// All sections in the radius are shown, and these and any others are what a mesher makes of the world and the light now.
    /// </summary>
    public void CheckMeshes(BlockLooks looks)
    {
        var mesher = new ExpectedMeshes(Voxels, looks, View.Light);
        MeshBuffer mesh = mesher.Mesh;
        int quads = 0;
        foreach (SectionPos s in SectionsInRadius())
        {
            Assert.True(Sink.Shown.ContainsKey(s), $"{s} is missing");
        }

        foreach ((SectionPos s, (byte[] Opaque, byte[] Translucent, byte[] Surface) shown) in Sink.Shown)
        {
            mesher.Build(s);
            Assert.True(mesh.Opaque.SequenceEqual(shown.Opaque) && mesh.Translucent.SequenceEqual(shown.Translucent)
                && mesh.Surface.Bytes.SequenceEqual(shown.Surface), $"{s} is out of date");
            quads += (mesh.OpaqueVertexCount + mesh.Surface.VertexCount) / 4;
        }

        Assert.True(quads > 1000, $"only {quads} quads in the test world");
    }

    /// <summary>In the radius, the built-in light equals that of a new and larger field solved from scratch.</summary>
    public void CheckLight(BlockLooks? looks = null)
    {
        var fresh = new VoxelLightField(Voxels, Layout, (looks ?? Looks).Light!, new LightSettings());
        (int cx, int cz) = ((int)Math.Floor(Eye.X / 16), (int)Math.Floor(Eye.Z / 16));
        int around = Streamer.Radius + 2;
        for (int z = -around; z <= around; z++)
        {
            for (int x = -around; x <= around; x++)
            {
                fresh.RequestColumn(cx + x, cz + z);
            }
        }

        while (fresh.Process(1 << 20) > 0)
        {
        }

        int from = -Streamer.Radius * 16, to = (Streamer.Radius + 1) * 16;
        for (int z = (cz * 16) + from; z < (cz * 16) + to; z++)
        {
            for (int x = (cx * 16) + from; x < (cx * 16) + to; x++)
            {
                for (int y = Layout.MinY; y < Layout.MaxY; y++)
                {
                    var cell = new Int3(x, y, z);
                    Assert.True(fresh.LightAt(cell) == View.Light!.LightAt(cell), $"light at {cell}");
                }
            }
        }
    }

    public void Dispose()
    {
        if (Builder is not null)
        {
            Builder.Building = null;
        }

        View?.Dispose();
        _streamer?.Dispose();
        Jobs.Dispose();
    }

    private sealed class LateBuilder : ISectionBuilder
    {
        public ISectionBuilder Inner { get; set; } = null!;

        public ISectionBuild CreateBuild() => Inner.CreateBuild();

        public bool IsEmpty(SectionPos section) => Inner.IsEmpty(section);

        public void EndUpdate() => Inner.EndUpdate();
    }
}

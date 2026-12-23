using System;
using System.Collections.Generic;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Mathematics;
using RedStrata.Entities.Serialization;
using RedStrata.World;
using RedStrata.World.Generation;
using RedStrata.World.Serialization;
using RedStrata.World.Voxels;
using RedStrata.Core.Serialization;
using RedStrata.Hosting;

namespace RedStrata.Server.Tests;

/// <summary>Shared constants and factories for the ServerGame integration rig. Holds no mutable state.</summary>
internal static partial class ServerGameRig
{
    /// <summary>Protocol id unique to the server integration tests.</summary>
    public const ulong ProtocolId = 0x52535445_53540002UL;

    /// <summary>World seed used by the rig.</summary>
    public const ulong Seed = 12345UL;

    /// <summary>Spawn position used by the test module.</summary>
    public static readonly Double3 Spawn = new Double3(8.5, 10.0, 8.5);

    /// <summary>Default hello payload used by the test clients.</summary>
    public static readonly byte[] Payload = { 0x68, 0x65, 0x6C, 0x6C, 0x6F };

    /// <summary>Builds a fresh registry containing the test position codec, frozen.</summary>
    public static ComponentCodecRegistry CreateCodecs()
    {
        var codecs = new ComponentCodecRegistry();
        codecs.Register(ComponentCodec<ServerGamePos>.Blittable("servergame.pos", 1,
            ComponentCodecFlags.Persistent | ComponentCodecFlags.Replicated));
        codecs.Freeze();
        return codecs;
    }

    /// <summary>Builds a fresh frozen material registry with one solid block state.</summary>
    public static MaterialRegistry CreateMaterials(out BlockStateId stone)
    {
        var materials = new MaterialRegistry();
        var stoneMat = materials.RegisterMaterial("test:stone", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision);
        stone = materials.RegisterBlockState("test:stone", stoneMat);
        materials.Freeze();
        return materials;
    }

    /// <summary>Creates a unique temporary world root directory.</summary>
    public static string NewRoot()
    {
        string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rs-servergame-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(root);
        return root;
    }

    /// <summary>Builds hosted world options for the given root directory.</summary>
    /// <param name="layoutRegions">When true, entities map to the real region of their position instead of (0,0).</param>
    public static HostedWorldOptions HostedOptions(string root, ComponentCodecRegistry? codecs, MaterialRegistry materials, bool layoutRegions = false) =>
        new HostedWorldOptions(root, new ServerGameEmptyGenerator(), Seed, WorldLayout.Standard, materials)
        {
            Codecs = codecs,
            RegionOf = layoutRegions ? LayoutRegionOf : (w, e) => new RegionPos(0, 0),
        };

    /// <summary>Maps a <see cref="ServerGamePos"/> entity to the region containing it.</summary>
    private static RegionPos LayoutRegionOf(RedStrata.Entities.EntityWorld entities, RedStrata.Entities.Entity entity)
    {
        if (!entities.TryGet(entity, out ServerGamePos p)) return default;
        return WorldLayout.RegionOfCell((int)Math.Floor(p.X), (int)Math.Floor(p.Z));
    }
}

/// <summary>Position component replicated for test players.</summary>
public struct ServerGamePos
{
    /// <summary>World X in metres.</summary>
    public double X;
    /// <summary>World Y in metres.</summary>
    public double Y;
    /// <summary>World Z in metres.</summary>
    public double Z;
}

/// <summary>Log sink that discards every message.</summary>
internal sealed class ServerGameNullSink : ILogSink
{
    /// <summary>Discards the message.</summary>
    public void Write(LogLevel level, string category, string message, Exception? error) { }
}

/// <summary>Generator producing only air.</summary>
internal sealed class ServerGameEmptyGenerator : IWorldGenerator
{
    /// <summary>Generator key.</summary>
    public GeneratorKey Key => new GeneratorKey("servergame.empty", 1);

    /// <summary>Adds the air stage.</summary>
    public void Build(GenerationGraph g) { g.AddMaterial(new AirStage()); }

    private sealed class AirStage : IMaterialStage
    {
        public string Name => "servergame.air";
        public int Radius => 0;

        public bool TryGetMaterial(int x, int y, int z, in ColumnSample sample, StageContext context, out MaterialId material)
        {
            material = MaterialId.Air;
            return false;
        }
    }
}

/// <summary>Base field with no terrain; used by the client voxel world.</summary>
internal sealed class ServerGameBlankField : IBaseField
{
    /// <summary>Generator key.</summary>
    public GeneratorKey Key => new GeneratorKey("servergame.blank", 1);

    /// <summary>Writes an empty column.</summary>
    public void SampleColumn(int x, int z, ref ColumnSample sample)
    {
        sample.Clear();
        sample.Surface = Fixed.Zero;
        sample.FluidSurface = Fixed.Zero;
        sample.Biome = 0;
    }

    /// <summary>No material.</summary>
    public MaterialId MaterialAt(int x, int y, int z, in ColumnSample sample) => default;

    /// <summary>No fluid.</summary>
    public MaterialId FluidAt(int x, int y, int z, in ColumnSample sample) => default;
}

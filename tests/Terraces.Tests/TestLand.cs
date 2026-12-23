using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Assets;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.Gameplay;
using RedStrata.Physics.Character;
using RedStrata.World;

namespace Terraces.Tests;

/// <summary>The game without a window, on a save directory of its own.</summary>
internal sealed class TestLand : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "terraces-tests", Guid.NewGuid().ToString("N"));

    private readonly bool _smooth;

    public TestLand(int x = 0, int z = 0, bool smooth = false)
    {
        _smooth = smooth;
        Directory.CreateDirectory(_directory);
        Open(x, z);
    }

    public GameWorld World { get; private set; } = null!;

    public Village Village { get; private set; } = null!;

    public Earthworks Works => Village.Works;

    /// <summary>A narrow body that walks for some time.</summary>
    public BodyState Walk(BodyState body, Double3 velocity, double seconds)
    {
        BodyMover mover = World.CreateMover(new BodySettings(HalfWidth: 0.2, Height: 1.8));
        for (int i = 0; i < seconds * 60; i++)
        {
            body.Velocity = new Double3(velocity.X, body.Velocity.Y, velocity.Z);
            mover.Step(ref body, 1.0 / 60);
        }

        return body;
    }

    /// <summary>What the pointer hits straight above a column, and on its way down.</summary>
    public PickHit PickDown(double x, double z) => World.Pick(new Double3(x, 90, z), new Double3(0, -1, 0), 200);

    /// <summary>Puts a building at a place where it is allowed.</summary>
    public Building Build(int kind, int x, int z, int turns = 0)
    {
        Refusal refusal = Village.Builder.Plan(kind, x, z, turns, out Building plan);
        if (refusal != Refusal.None) throw new InvalidOperationException($"Refused at {x}, {z}: {refusal}.");
        Village.Builder.Build(plan);
        return plan;
    }

    /// <summary>Goes so far away for so long that the land at the start leaves memory.</summary>
    public void GoAway()
    {
        if (!World.Save().Ok) throw new InvalidOperationException("Not saved."); // Changed land leaves only after it is written.
        for (int i = 0; i < 150 * Land.StepsPerSecond; i++) World.Step(new Double3(2000, 0, 2000));
    }

    /// <summary>Saves and closes the world and opens it again.</summary>
    public void Reopen(int x = 0, int z = 0)
    {
        World.Dispose();
        Open(x, z);
    }

    /// <summary>Lets time pass around a place.</summary>
    public void Run(double seconds, int x, int z)
    {
        for (int i = 0; i < seconds * Land.StepsPerSecond; i++) World.Step(new Double3(x, 0, z));
    }

    /// <summary>A hash of all water within a distance, to the last drop.</summary>
    public ulong WaterHash(int x, int z, int reach)
    {
        ulong hash = 0;
        for (int cz = z - reach; cz <= z + reach; cz++)
        {
            for (int cx = x - reach; cx <= x + reach; cx++) hash = Hash64.Mix(hash, Village.Water.DepthAt(cx, cz));
        }

        return hash;
    }

    /// <summary>One whole stroke that stays in its place.</summary>
    public void Stroke(Tool tool, int x, int z, int size)
    {
        Works.Begin(tool, x, z, size);
        Works.End();
    }

    public Fixed Height(int x, int z) =>
        World.Voxels.TryGetSurface(x, z, out Fixed top, out _) ? top : throw new InvalidOperationException($"No land at {x}, {z}.");

    /// <summary>All columns within a distance.</summary>
    public Dictionary<(int X, int Z), TerrainSpan[]> Copy(int x, int z, int reach)
    {
        var columns = new Dictionary<(int, int), TerrainSpan[]>();
        for (int cz = z - reach; cz <= z + reach; cz++)
        {
            for (int cx = x - reach; cx <= x + reach; cx++) columns.Add((cx, cz), World.Voxels.ColumnSpans(cx, cz));
        }

        return columns;
    }

    /// <summary>A hash of the land within a distance: every layer with its material and its height.</summary>
    public ulong Hash(int x, int z, int reach)
    {
        ulong hash = 0;
        for (int cz = z - reach; cz <= z + reach; cz++)
        {
            for (int cx = x - reach; cx <= x + reach; cx++)
            {
                foreach (TerrainSpan span in World.Voxels.ColumnSpans(cx, cz))
                {
                    hash = Hash64.Mix(Hash64.Mix(hash, (long)span.Raw), span.Fill);
                }
            }
        }

        return hash;
    }

    /// <summary>The build cooks the models and puts them beside the tests.</summary>
    public static AssetPack OpenPack() => AssetPack.Open(Path.Combine(AppContext.BaseDirectory, Village.PackPath));

    public void Dispose()
    {
        World.Dispose();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void Open(int x, int z)
    {
        World = Land.Open(_directory, out Land land, viewRadius: 3, workerThreads: 1, smooth: _smooth);
        using AssetPack pack = OpenPack();
        Village = new Village(World, land, pack);
        World.LoadArea(new Double3(x, 0, z));
    }
}

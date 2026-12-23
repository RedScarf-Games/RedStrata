using System;
using System.Buffers.Binary;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Gameplay;
using RedStrata.Physics.Character;
using RedStrata.Testing;
using RedStrata.World;

namespace Delve.Game.Tests;

/// <summary>Bodies stand on the drawn cubes. Older versions let them stand at the fractional height of the hills, inside the top cube.</summary>
public sealed class SurfaceTests
{
    private const ulong Seed = 20261219;
    private const double HalfWidth = 0.3;
    private const int FeetOffset = 1; // after the version
    private const int PhaseOffset = 1 + 9 * 8 + 8; // after position, view, vitals and clock
    private const int SpawnOffset = PhaseOffset + 1;

    [Test]
    public void StandingFeetAreAtTheTopOfTheDrawnCube()
    {
        int partial = 0;
        foreach (ulong seed in new ulong[] { Seed, 7, 987654321 })
        {
            using DelveGame g = TestWorld.Open(seed);
            BodyMover mover = Mover(g);
            var random = new Random((int)(seed % 1000));
            for (int i = 0; i < 300; i++)
            {
                int x = random.Next(-60, 60), z = random.Next(-60, 60);
                int top = DrawnTop(g, x, z);
                var body = new BodyState { Feet = new Double3(x + 0.5, top + 0.7, z + 0.5) };
                for (int step = 0; step < 120 && !body.Grounded; step++) mover.Step(ref body, DelveGame.Step);
                Assert.True(body.Grounded, $"seed {seed}, column {x} {z}: no ground");
                Assert.Near(top, body.Feet.Y, 1e-6);
                if (DelveHillsStage.GroundHeight(seed, x, z).Metres % 1 != 0) partial++;
            }
        }

        Assert.True(partial > 800, "too few columns with a fractional height: " + partial);
    }

    [Test]
    public void SpawnIsAtTheTopOfTheDrawnCube()
    {
        using DelveGame g = TestWorld.Open(Seed);
        Assert.Equal((double)DrawnTop(g, 0, 0), g.Player.Feet.Y, "spawn");
        TestWorld.Idle(g, 0.5);
        Assert.Near(DrawnTop(g, 0, 0), g.Player.Feet.Y, 1e-6);
    }

    [Test]
    public void ABodyInsideTheTopCubeComesOutOnTop()
    {
        using DelveGame g = TestWorld.Open(Seed);
        BodyMover mover = Mover(g);
        var random = new Random(3);
        for (int i = 0; i < 100; i++)
        {
            Double3 old = OldFeet(g, random, out int top);
            var body = new BodyState { Feet = old };
            for (int step = 0; step < 30; step++) mover.Step(ref body, DelveGame.Step);
            Assert.True(body.Grounded, $"{old}: no ground");
            Assert.Near(top, body.Feet.Y, 1e-6);
        }
    }

    [Test]
    public void APlayerSavedInsideTheTopCubeComesOutOnTop()
    {
        using DelveGame g = TestWorld.Open(Seed);
        byte[] record = g.EncodePlayerRecord();
        var random = new Random(9);
        for (int i = 0; i < 40; i++)
        {
            Double3 old = OldFeet(g, random, out int top);
            Assert.True(g.TryLoadPlayerRecord(OldRecord(record, old, GamePhase.Playing)), "record loads");
            Assert.Near(top, g.Player.Feet.Y, 1e-6);
            double health = g.Vitals.Health;
            TestWorld.Idle(g, 0.25);
            Assert.True(g.Player.OnGround, $"{old}: in the air");
            Assert.Near(top, g.Player.Feet.Y, 1e-6);
            Assert.Equal(health, g.Vitals.Health, "unhurt");
        }
    }

    [Test]
    public void RespawnAtAnOldSpawnPointComesOutOnTop()
    {
        using DelveGame g = TestWorld.Open(Seed);
        Double3 old = OldFeet(g, new Random(4), out int top);
        Assert.True(g.TryLoadPlayerRecord(OldRecord(g.EncodePlayerRecord(), old, GamePhase.Dead)), "record loads");
        g.Respawn();
        Assert.True(g.Player.Feet.Y >= top, "respawned inside the ground at " + g.Player.Feet.Y);
        TestWorld.Idle(g, 0.25);
        Assert.True(g.Player.OnGround, "in the air");
        Assert.True(g.Player.Feet.Y >= top, "fell into the ground to " + g.Player.Feet.Y);
    }

    [Test]
    public void AnOldSaveOpensWithThePlayerOnTop()
    {
        string dir = TestWorld.NewDir();
        try
        {
            Double3 old;
            int top;
            byte[] record;
            using (DelveGame g = DelveGame.Open(dir, Seed))
            {
                old = OldFeet(g, new Random(1), out top);
                record = OldRecord(g.EncodePlayerRecord(), old, GamePhase.Playing);
            }

            // The game itself no longer writes such a record.
            var registry = new MaterialRegistry();
            _ = new DelveMaterials(registry, DelveContent.Create());
            using (GameWorld world = GameWorld.Open(new GameWorldOptions(dir, Seed, registry, new DelveGenerator()) { Layout = WorldLayout.Standard }))
            {
                world.Hosted.WritePlayerRecord(1, record);
                Assert.True(world.Save().Ok, "saved");
            }

            using DelveGame r = DelveGame.Open(dir, Seed);
            Assert.True(r.DamagedRecordCopy is null, "record accepted");
            Assert.Equal(old.X, r.Player.Feet.X, "x");
            Assert.Equal(old.Z, r.Player.Feet.Z, "z");
            TestWorld.Idle(r, 0.5);
            Assert.Near(top, r.Player.Feet.Y, 1e-6);
        }
        finally
        {
            TestWorld.Cleanup(dir);
        }
    }

    private static BodyMover Mover(DelveGame g) => new(new BodySettings(HalfWidth, 0.9), g.World.Collision, g.World.Fluids);

    /// <summary>A place on open ground where the old version let a body stand, and the top of the cubes that are drawn there.</summary>
    private static Double3 OldFeet(DelveGame g, Random random, out int top)
    {
        while (true)
        {
            double x = random.Next(-60, 60) + random.NextDouble(), z = random.Next(-60, 60) + random.NextDouble();
            double feet = double.MinValue;
            bool open = true;
            top = int.MinValue;
            for (int cx = (int)Math.Floor(x - HalfWidth); cx <= (int)Math.Floor(x + HalfWidth); cx++)
            for (int cz = (int)Math.Floor(z - HalfWidth); cz <= (int)Math.Floor(z + HalfWidth); cz++)
            {
                Fixed ground = DelveHillsStage.GroundHeight(Seed, cx, cz);
                open &= DrawnTop(g, cx, cz) == ground.CeilCell; // no tree and no cave entrance
                feet = Math.Max(feet, ground.Metres);
                top = Math.Max(top, ground.CeilCell);
            }

            if (open && feet < top) return new Double3(x, feet, z);
        }
    }

    /// <summary>Top of the highest cube with collision in a column. The mesh draws every such cell as a whole cube.</summary>
    private static int DrawnTop(DelveGame g, int x, int z)
    {
        for (int y = 120; y > -60; y--)
        {
            if (g.World.Voxels.Materials.HasCollision(g.World.Voxels.Cell(new Int3(x, y, z)).Material)) return y + 1;
        }

        throw new InvalidOperationException($"Column {x} {z} is empty.");
    }

    private static byte[] OldRecord(byte[] record, Double3 feet, GamePhase phase)
    {
        byte[] old = record.AsSpan().ToArray();
        BinaryPrimitives.WriteDoubleLittleEndian(old.AsSpan(FeetOffset), feet.X);
        BinaryPrimitives.WriteDoubleLittleEndian(old.AsSpan(FeetOffset + 8), feet.Y);
        BinaryPrimitives.WriteDoubleLittleEndian(old.AsSpan(FeetOffset + 16), feet.Z);
        old[PhaseOffset] = (byte)phase;
        BinaryPrimitives.WriteInt32LittleEndian(old.AsSpan(SpawnOffset), (int)Math.Floor(feet.X));
        BinaryPrimitives.WriteInt32LittleEndian(old.AsSpan(SpawnOffset + 4), (int)Math.Floor(feet.Y));
        BinaryPrimitives.WriteInt32LittleEndian(old.AsSpan(SpawnOffset + 8), (int)Math.Floor(feet.Z));
        BinaryPrimitives.WriteUInt32LittleEndian(old.AsSpan(old.Length - 4), Crc32C.Compute(old.AsSpan(0, old.Length - 4)));
        return old;
    }
}

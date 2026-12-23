#if RS_MEASURE
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using RedStrata.App;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Gameplay;
using RedStrata.Platform;
using RedStrata.Platform.Mobile;
using RedStrata.View;

namespace Terraces.Android;

// The second half of the check: the village of the demo around the middle of the world, what a player adds to it and takes from it by touch,
// and its pictures and frame times in both views.
internal sealed partial class SelfCheckRun
{
    private const int TapFrames = 3;
    private const int RoadExtent = 64; // Columns -64..63 hold every road of the check.
    private const double HouseZ = 30; // South of the village of the demo, where nothing stands yet.

    private VillageState _earlier, _saved;
    private Building _removed;
    private ulong _savedLand;
    private GroundState _savedGround;
    private long _savedWater;
    private double _turned; // Seconds of camera movement around the village.

    private readonly record struct VillageState(int Buildings, ulong BuildingsHash, int Roads, ulong RoadsHash)
    {
        public override string ToString() => $"buildings={Buildings} ({BuildingsHash:X16}) roadColumns={Roads} ({RoadsHash:X16})";
    }

    // The corners of the ground that the player sees, and the water and the springs on it.
    private readonly record struct GroundState(ulong Shape, int WetColumns, ulong Water)
    {
        public override string ToString() => $"ground={Shape:X16} wetColumns={WetColumns} ({Water:X16})";
    }

    private void VillageStep(MobileSession session, IGameWindow window, WorldView view, int frame)
    {
        OrbitCamera camera = _game.Camera;
        Village village = _game.Village;
        switch (_phase)
        {
            case Phase.Village:
                if (frame == 0)
                {
                    Press(session, Key.V, down: false);
                    _game.DemoVillage(0, 0);
                    VillageState built = State(village);
                    Console.WriteLine($"selfcheck village: demo village built, {built}");
                    Check(built.Buildings >= 6 && built.Roads > 100, "the demo builds its village");
                    Look(camera, 0, HouseZ, distance: 45, pitch: -0.8);
                }
                else if (frame > SettleFrames && view.IsComplete)
                {
                    _earlier = State(village);
                    Press(session, Key.D3, down: true);
                    Next(Phase.AddRoad);
                }

                break;
            case Phase.AddRoad:
                if (frame == 0)
                {
                    Press(session, Key.D3, down: false);
                }
                else if (frame <= DragFrames + 2)
                {
                    Drag(session, window, frame - 1, 0.35, 0.68, 0.3);
                }
                else if (frame > 30)
                {
                    VillageState state = State(village);
                    Console.WriteLine($"selfcheck village: road by a drag, {state}");
                    Check(state.Roads > _earlier.Roads, "a drag with the road tool makes a road");
                    _earlier = state;
                    Press(session, Key.D4, down: true);
                    Next(Phase.AddHouse);
                }

                break;
            case Phase.AddHouse:
                if (frame == 0)
                {
                    Press(session, Key.D4, down: false);
                    (int x, int z) = HouseSite(village);
                    Look(camera, x + 0.5, z + 0.5, distance: 45, pitch: -1.3);
                }
                else if (frame > SettleFrames && frame <= SettleFrames + TapFrames + 1)
                {
                    Tap(session, window, frame - SettleFrames - 1);
                }
                else if (frame > SettleFrames + 30)
                {
                    VillageState state = State(village);
                    Console.WriteLine($"selfcheck village: house by a tap, {state}");
                    Check(state.Buildings == _earlier.Buildings + 1, "a tap with the build tool builds a house");
                    _earlier = state;

                    // A building of the demo comes to the middle of the screen, where the next tap removes it.
                    _removed = Demo(village);
                    Look(camera, _removed.Position.X, _removed.Position.Z, distance: 45, pitch: -1.3);
                    Press(session, Key.D6, down: true);
                    Next(Phase.Remove);
                }

                break;
            case Phase.Remove:
                if (frame == 0)
                {
                    Press(session, Key.D6, down: false);
                }
                else if (frame > SettleFrames && frame <= SettleFrames + TapFrames + 1)
                {
                    Tap(session, window, frame - SettleFrames - 1);
                }
                else if (frame > SettleFrames + 30)
                {
                    VillageState state = State(village);
                    Console.WriteLine($"selfcheck village: {_removed.Type.Name} removed by a tap, {state}");
                    Check(state.Buildings == _earlier.Buildings - 1, "a tap with the remove tool removes a building");
                    Press(session, Key.D1, down: true); // No mark of a building in the pictures.
                    Look(camera, 0, 0, distance: 70, pitch: -0.4);
                    Next(Phase.VillagePerspective);
                }

                break;
            case Phase.VillagePerspective:
                if (frame == 0)
                {
                    Press(session, Key.D1, down: false);
                }
                else if (frame > SettleFrames && view.IsComplete && _game.Far.IsComplete)
                {
                    Picture(window, "village-perspective");
                    Press(session, Key.V, down: true);
                    camera.Distance = 55;
                    camera.Pitch = -0.8;
                    Next(Phase.VillageParallel);
                }

                break;
            case Phase.VillageParallel:
                if (frame == 0)
                {
                    Press(session, Key.V, down: false);
                }
                else if (frame > SettleFrames && view.IsComplete && _game.Far.IsComplete)
                {
                    Check(camera.Orthographic, "the V key switches to the parallel view of the village");
                    Picture(window, "village-parallel");
                    Next(Phase.WarmVillageParallel);
                }

                break;
            case Phase.WarmVillageParallel:
                Orbit(camera);
                if (Seconds > WarmupSeconds)
                {
                    Next(Phase.MeasureVillageParallel);
                }

                break;
            case Phase.MeasureVillageParallel:
                Orbit(camera);
                if (MeasureVillage("parallel"))
                {
                    Press(session, Key.V, down: true);
                    camera.Distance = 70;
                    camera.Pitch = -0.4;
                    Next(Phase.WarmVillagePerspective);
                }

                break;
            case Phase.WarmVillagePerspective:
                if (frame == 0)
                {
                    Press(session, Key.V, down: false);
                }

                Orbit(camera);
                if (Seconds > WarmupSeconds)
                {
                    Next(Phase.MeasureVillagePerspective);
                }

                break;
            case Phase.MeasureVillagePerspective:
                Orbit(camera);
                if (MeasureVillage("perspective"))
                {
                    _finished = true;
                    Finish(); // The game saves as it ends.
                }

                break;
        }
    }

    // The free column nearest to the place south of the village where the game lets a house stand. The tap goes there.
    private (int X, int Z) HouseSite(Village village)
    {
        for (int ring = 0; ring <= 12; ring++)
        {
            for (int dz = -ring; dz <= ring; dz++)
            {
                for (int dx = -ring; dx <= ring; dx++)
                {
                    (int x, int z) = (dx, (int)HouseZ + dz);
                    if (village.Builder.Plan(0, x, z, 0, out _) == Refusal.None)
                    {
                        Console.WriteLine($"selfcheck village: free site for a house at {x}, {z}");
                        return (x, z);
                    }
                }
            }
        }

        Check(false, "there is a free site for a house south of the village");
        return (0, (int)HouseZ);
    }

    private static void Look(OrbitCamera camera, double x, double z, double distance, double pitch)
    {
        camera.Yaw = 0.6;
        camera.Distance = distance;
        camera.Pitch = pitch;
        camera.Focus = new Double3(x, camera.Focus.Y, z);
        camera.Snap();
    }

    // The camera turns around the village while its focus goes round a circle of 12 m.
    private void Orbit(OrbitCamera camera)
    {
        long now = Stopwatch.GetTimestamp();
        double dt = _last == 0 ? 0 : Math.Min((now - _last) / (double)Stopwatch.Frequency, 0.1);
        _turned += dt;
        camera.Yaw += 0.2 * dt;
        camera.Focus = new Double3(12 * Math.Cos(_turned * 0.3), camera.Focus.Y, 12 * Math.Sin(_turned * 0.3));
        Sample(now);
    }

    private bool MeasureVillage(string name)
    {
        if (Seconds < MeasureSeconds)
        {
            return false;
        }

        int radius = _game.World.Columns.Radius;
        Console.WriteLine($"selfcheck perf {_name} village {name}: {_times.Summary()}; radius={radius} farTiles={_game.Far.TileCount} waterChunks={_game.Village.Water.AwakeChunks}; {FrameTimes.Memory()}");
        return true;
    }

    // One finger touches the middle of the screen for a few frames.
    private static void Tap(MobileSession session, IGameWindow window, int frame)
    {
        TouchPhase phase = frame == 0 ? TouchPhase.Began : frame >= TapFrames ? TouchPhase.Ended : TouchPhase.Held;
        session.Touch(new TouchEvent(Finger, phase, window.Width * 0.5f, window.Height * 0.5f));
    }

    // The building of the demo with the lowest column: not the house that was just built south of the village.
    private static Building Demo(Village village)
    {
        List<Building> buildings = Buildings(village);
        return buildings[0].Z < HouseZ - 10 ? buildings[0] : buildings.Find(b => b.Z < HouseZ - 10);
    }

    // The loaded buildings, by their lowest column.
    private static List<Building> Buildings(Village village)
    {
        var byKind = new List<Building>[BuildingKind.All.Length];
        for (int i = 0; i < byKind.Length; i++)
        {
            byKind[i] = [];
        }

        village.Buildings.Collect(byKind);
        var all = new List<Building>();
        foreach (List<Building> list in byKind)
        {
            all.AddRange(list);
        }

        all.Sort((a, b) => a.Id.CompareTo(b.Id));
        return all;
    }

    private static GroundState Ground(GameWorld world, Village village)
    {
        ulong shape = 0, water = 0;
        int wet = 0;
        for (int z = -RoadExtent; z < RoadExtent; z++)
        {
            for (int x = -RoadExtent; x < RoadExtent; x++)
            {
                Heights.TryGetCorners(world.Voxels, x, z, out GroundCorners corners);
                shape = Hash64.Mix(Hash64.Mix2(shape, corners.H00, corners.H10), ((long)corners.H01 << 32) ^ (uint)corners.H11);
                int depth = village.Water.DepthAt(x, z);
                wet += depth > 0 ? 1 : 0;
                water = Hash64.Mix2(water, depth, (int)village.Water.SourceAt(x, z));
            }
        }

        return new GroundState(shape, wet, water);
    }

    private static VillageState State(Village village)
    {
        List<Building> buildings = Buildings(village);
        var bytes = new ByteWriter();
        foreach (Building building in buildings)
        {
            Building.Write(building, bytes);
        }

        ulong buildingsHash = XxHash64.Compute(bytes.WrittenSpan);
        int roads = 0;
        ulong roadsHash = 0;
        Span<byte> column = stackalloc byte[8];
        for (int z = -RoadExtent; z < RoadExtent; z++)
        {
            for (int x = -RoadExtent; x < RoadExtent; x++)
            {
                if (village.Roads[x, z])
                {
                    roads++;
                    BinaryPrimitives.WriteInt32LittleEndian(column, x);
                    BinaryPrimitives.WriteInt32LittleEndian(column[4..], z);
                    roadsHash = XxHash64.Compute(column, roadsHash);
                }
            }
        }

        return new VillageState(buildings.Count, buildingsHash, roads, roadsHash);
    }
}
#endif

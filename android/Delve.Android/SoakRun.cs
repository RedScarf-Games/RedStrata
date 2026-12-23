#if RS_MEASURE
using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using Delve.Game;
using RedStrata.Core.Mathematics;
using RedStrata.Gameplay;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace Delve.Android;

/// <summary>
/// A long run of a measurement build without anyone at the device: in turns of three minutes the player walks on the surface and digs and
/// builds, then does the same in a room carved below Y 40, where it is dark enough for hostile mobs. The player is kept alive. One line a minute
/// says where it is and what the managed heap holds.
/// </summary>
internal sealed class SoakRun(DelveApp app)
{
    public const string Argument = "--measure-soak";

    private const double Turn = 180, Surface = 90, Speed = 5, EditEvery = 2.5;
    private const int RoomY = 24, RoomHalf = 4, RoomHeight = 4;

    private readonly MobView[] _mobs = new MobView[256];
    private long _start;
    private long _last;
    private double _nextEdit = 5;
    private int _minute;
    private int _edits;
    private int _rooms;
    private int _mostHostile;
    private Int3 _room;
    private bool _below;

    public void Step(DelveGame game, GameWorld world, bool complete)
    {
        long now = Stopwatch.GetTimestamp();
        if (_start == 0)
        {
            if (!complete)
            {
                return;
            }

            _start = _last = now;
            Console.WriteLine("Soak began.");
        }

        double time = (now - _start) / (double)Stopwatch.Frequency;
        double dt = Math.Min(0.1, (now - _last) / (double)Stopwatch.Frequency);
        _last = now;

        Vitals(game) = PlayerVitals.Fresh();
        VoxelWorld voxels = world.Voxels;
        Double3 feet = game.Player.Feet;
        bool below = time % Turn >= Surface;
        // Four legs of a square, so that the walk reaches new ground and comes back.
        double heading = (int)(time / Turn) % 4 * Math.PI / 2;

        if (below)
        {
            if (!_below)
            {
                _room = new Int3((int)Math.Floor(feet.X), RoomY, (int)Math.Floor(feet.Z));
                Carve(world, _room);
                _rooms++;
                game.Teleport(new Double3(_room.X + 0.5, RoomY + 0.01, _room.Z + 0.5));
            }

            Yaw(app) = time * 0.3;
            Pitch(app) = -0.1;
        }
        else
        {
            var at = new Double3(feet.X + (Math.Cos(heading) * Speed * dt), 0, feet.Z + (Math.Sin(heading) * Speed * dt));
            var cell = new Int3((int)Math.Floor(at.X), 120, (int)Math.Floor(at.Z));
            ChunkPos chunk = WorldLayout.ChunkOf(cell);
            if (world.IsColumnLoaded(chunk.X, chunk.Z))
            {
                while (cell.Y > voxels.Layout.MinY && !voxels.Solid(cell))
                {
                    cell = new Int3(cell.X, cell.Y - 1, cell.Z);
                }

                game.Teleport(new Double3(at.X, cell.Y + 1.05, at.Z));
            }

            Yaw(app) = game.Player.Yaw + (Math.Sin(time * 0.4) * 0.02);
            Pitch(app) = -0.25;
        }

        _below = below;
        if (time >= _nextEdit)
        {
            _nextEdit += EditEvery;
            Edit(game, world);
        }

        int hostile = 0;
        int count = game.CopyMobs(_mobs);
        for (int i = 0; i < count; i++)
        {
            if (_mobs[i].Kind >= MobKind.Crawler)
            {
                hostile++;
            }
        }

        _mostHostile = Math.Max(_mostHostile, hostile);
        if (time >= (_minute + 1) * 60)
        {
            _minute++;
            feet = game.Player.Feet;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"Soak minute {_minute}: at {feet.X:F0} {feet.Y:F0} {feet.Z:F0}, mobs {count}, hostile {hostile} (most {_mostHostile}), edits {_edits}, rooms {_rooms}, managed {GC.GetTotalMemory(false) / 1048576.0:F1} MB, gc {GC.CollectionCount(0)}/{GC.CollectionCount(GC.MaxGeneration)}."));
            _mostHostile = 0;
        }
    }

    /// <summary>Digs one cell next to the player, or puts a block there if it is empty.</summary>
    private void Edit(DelveGame game, GameWorld world)
    {
        VoxelWorld voxels = world.Voxels;
        Double3 feet = game.Player.Feet;
        int side = (_edits % 5) - 2;
        var cell = new Int3((int)Math.Floor(feet.X) + 3, (int)Math.Floor(feet.Y) - (_edits % 2), (int)Math.Floor(feet.Z) + side);
        if (!world.CanEdit(cell))
        {
            return;
        }

        if (voxels.Solid(cell))
        {
            voxels.Excavate(cell);
        }
        else
        {
            voxels.Fill(cell, game.Materials.Material(BlockKind.Cobble));
        }

        _edits++;
    }

    private void Carve(GameWorld world, Int3 center)
    {
        VoxelWorld voxels = world.Voxels;
        for (int x = -RoomHalf; x <= RoomHalf; x++)
        {
            for (int z = -RoomHalf; z <= RoomHalf; z++)
            {
                for (int y = 0; y < RoomHeight; y++)
                {
                    var cell = new Int3(center.X + x, center.Y + y, center.Z + z);
                    if (world.CanEdit(cell) && voxels.Solid(cell))
                    {
                        voxels.Excavate(cell);
                        _edits++;
                    }
                }
            }
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_vitals")]
    private static extern ref PlayerVitals Vitals(DelveGame game);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_yaw")]
    private static extern ref double Yaw(DelveApp app);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_pitch")]
    private static extern ref double Pitch(DelveApp app);
}
#endif

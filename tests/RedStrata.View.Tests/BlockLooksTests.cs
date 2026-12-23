using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using RedStrata.Core.Jobs;
using RedStrata.Core.Mathematics;
using RedStrata.Lighting;
using RedStrata.Meshing;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.View.Tests;

public sealed class BlockLooksTests
{
    [Test]
    public void EveryColourHasItsOwnLayer()
    {
        (MaterialRegistry materials, int[] colors) = Make(256);
        BlockLooks looks = BlockLooks.FromColors(materials, colors);
        Assert.Equal(256, looks.LayerColors.Length);
        var layers = new HashSet<ushort>();
        for (int i = 1; i <= 256; i++)
        {
            VoxelAppearance look = looks.Appearance(new CellInfo(new MaterialId((ushort)i), default, default, 0));
            Assert.Equal(VoxelRenderMode.Opaque, look.Mode);
            Assert.True(look.TopLayer == look.SideLayer && look.SideLayer == look.BottomLayer);
            Assert.Equal(colors[i], looks.LayerColors[look.TopLayer]);
            Assert.True(layers.Add(look.TopLayer));
        }

        (materials, colors) = Make(257);
        Assert.Throws<ArgumentException>(() => BlockLooks.FromColors(materials, colors));
        colors[257] = colors[1] | unchecked((int)0xFF000000);
        Assert.Equal(256, BlockLooks.FromColors(materials, colors).LayerColors.Length, "equal colours share a layer, and only 24 bits count");
        Assert.Throws<ArgumentException>(() => BlockLooks.FromColors(materials, colors.AsSpan(1)));
    }

    [Test]
    public void FlagsDecideHowACellIsDrawnAndLit()
    {
        using var s = new ViewStage();
        Check(default, default, VoxelRenderMode.Invisible, 0);
        Check(s.Soil, default, VoxelRenderMode.Opaque, 15);
        Check(s.Soil, s.Water, VoxelRenderMode.Opaque, 15);
        Check(default, s.Water, VoxelRenderMode.Translucent, 0);
        Check(s.Glass, default, VoxelRenderMode.Cutout, 0);
        Check(s.Loam, default, VoxelRenderMode.Surface, 15);
        Check(new MaterialId(999), default, VoxelRenderMode.Invisible, 0);

        void Check(MaterialId material, MaterialId fluid, VoxelRenderMode mode, int opacity)
        {
            var cell = new CellInfo(material, default, fluid, 0);
            Assert.Equal(mode, s.Looks.Appearance(cell).Mode);
            Assert.Equal(new LightProps(0, (byte)opacity), s.Looks.Light!(cell));
        }
    }

    [Test]
    public void DelegatesAreUsedAsGiven()
    {
        AppearanceResolver look = (in CellInfo _) => default;
        Assert.True(ReferenceEquals(look, new BlockLooks(look).Appearance));
        Assert.Null(new BlockLooks(look).Light);
        Assert.Equal(0, new BlockLooks(look).LayerColors.Length);
        Assert.Throws<ArgumentNullException>(() => new BlockLooks(null!));
    }

    [Test]
    public void ContentThatTheGameNoLongerHasIsAMagentaCube()
    {
        var game = new MaterialRegistry();
        game.RegisterMaterial("t:soil", MaterialFlags.Solid | MaterialFlags.Opaque);
        BlockLooks colors = BlockLooks.FromColors(game, [0, 0x5CA840]);
        VoxelAppearance[] table = [default, new(VoxelRenderMode.Opaque, 0, 0, 0)];
        Check(colors);
        Check(new BlockLooks((in CellInfo c) => table[c.Material.Value], (in CellInfo c) => new LightProps(0, (byte)(15 * c.Material.Value))));

        void Check(BlockLooks looks)
        {
            Assert.True(ReferenceEquals(looks, looks.WithPlaceholders(game)), "nothing is missing");

            MaterialRegistry world = ViewStage.WithRemovedContent(game);
            var gone = new MaterialId(2);
            BlockLooks shown = looks.WithPlaceholders(world);
            foreach (CellInfo cell in new CellInfo[]
            {
                new(gone, default, default, 0), new(default, default, gone, 0), new(new MaterialId(1), new BlockStateId(1), default, 0),
            })
            {
                Assert.Equal(BlockLooks.Placeholder, shown.Appearance(cell));
                Assert.Equal(new LightProps(0, 15), shown.Light!(cell));
            }

            var soil = new CellInfo(new MaterialId(1), default, default, 0);
            Assert.Equal(looks.Appearance(soil), shown.Appearance(soil));
            Assert.Equal(looks.LayerColors.Length, shown.LayerColors.Length);

            // The view does it by itself.
            using var jobs = new JobScheduler(2);
            var voxels = new VoxelWorld(ViewStage.Layout, world, new Ground(gone, gone, default));
            voxels.EnableTerrainCache(jobs, 512);
            using var streamer = new ColumnStreamer(voxels, jobs, (_, _) => true, 2) { Radius = 2 };
            var sink = new FakeSink();
            using var view = new WorldView(sink, streamer, looks, new WorldViewOptions());
            streamer.SetFocus([new Double3(8, 10, 8)]);
            long start = Stopwatch.GetTimestamp();
            while (!view.IsComplete && Stopwatch.GetElapsedTime(start).TotalSeconds < 30)
            {
                view.Update(new Double3(8, 10, 8));
                Thread.Yield();
            }

            Assert.True(view.IsComplete);
            int vertices = 0;
            foreach ((byte[] opaque, _, _) in sink.Shown.Values)
            {
                for (int at = 0; at < opaque.Length; at += 8, vertices++)
                {
                    Assert.Equal(BlockLooks.PlaceholderLayer, BinaryPrimitives.ReadUInt16LittleEndian(opaque.AsSpan(at + 4)));
                }
            }

            Assert.True(vertices > 1000, $"only {vertices} vertices");
        }
    }

    private static (MaterialRegistry Materials, int[] Colors) Make(int count)
    {
        var materials = new MaterialRegistry();
        int[] colors = new int[count + 1];
        for (int i = 1; i <= count; i++)
        {
            materials.RegisterMaterial("t:m" + i, MaterialFlags.Solid | MaterialFlags.Opaque);
            colors[i] = i * 517;
        }

        return (materials, colors);
    }
}

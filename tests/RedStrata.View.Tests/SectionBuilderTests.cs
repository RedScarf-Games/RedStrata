using System;
using RedStrata.Core.Mathematics;
using RedStrata.Lighting;
using RedStrata.Meshing;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.View.Tests;

/// <summary>Meshes that workers make from copied columns are the ones that <see cref="SectionMesher"/> makes of the world.</summary>
public sealed class SectionBuilderTests
{
    [Test]
    public void EnclosedGlassIsNotEmpty()
    {
        using var s = new ViewStage();
        for (int i = 0; i < 48 * 48; i++)
        {
            int x = (i % 48) - 16, z = (i / 48) - 16;
            bool inside = x >> 4 == 0 && z >> 4 == 0;
            s.Voxels.SetColumn(x, z, inside
                ? [TerrainSpan.Make(-32, 0, s.Rock, default), TerrainSpan.Make(0, 16, s.Glass, default), TerrainSpan.Make(16, 32, s.Rock, default)]
                : [TerrainSpan.Make(-32, 32, s.Rock, default)]);
        }

        s.Open(s.Dark);
        s.Complete();
        var builder = new CubeSectionBuilder(s.Voxels, s.Dark, null);
        Assert.False(builder.IsEmpty(new SectionPos(0, 0, 0)), "glass draws the faces between its own cells");
        s.CheckMeshes(s.Dark);
    }

    [Test]
    public void CopiedColumnsGiveTheSameMeshes()
    {
        for (int seed = 0; seed < 6; seed++)
        {
            using var s = new ViewStage(stepped: seed % 3 == 1, smooth: seed % 3 == 2);
            BlockStateId post = s.Materials.RegisterBlockState("t:post", s.Glass);
            BlockStateId brick = s.Materials.RegisterBlockState("t:brick", s.Rock);
            BlockLooks looks = LooksOf(s);
            s.Streamer.EnableLight(s.Lamps.Light!);
            s.Streamer.SetFocus([s.Eye]);
            var random = new Random(seed);
            for (int i = 0; i < 400 * seed; i++)
            {
                var cell = new Int3(random.Next(-24, 40), random.Next(-32, 32), random.Next(-24, 40));
                switch (random.Next(9))
                {
                    case 0: s.Voxels.SetBlock(cell, post); break;
                    case 1: s.Voxels.SetBlock(cell, brick); break;
                    case 2: s.Voxels.AddObject(cell, i + 1); break;
                    case 3: s.Voxels.Excavate(cell); break;
                    case 4 when i % 20 == 0:
                        s.Voxels.SetColumn(cell.X, cell.Z, random.Next(3) switch
                        {
                            0 => [],
                            1 => [TerrainSpan.Make(-32, 32, s.Rock, default)],
                            _ => [TerrainSpan.Make(-20, Math.Max(cell.Y | 1, -19), s.Soil, default), TerrainSpan.Make(Math.Max(cell.Y | 1, -19), 32, default, s.Water)],
                        });
                        break;
                    case 5 or 6: s.Voxels.SetSurface(cell.X, cell.Z, new Fixed(random.Next(-20 * 256, 20 * 256)), random.Next(4) == 0 ? s.Rock : s.Loam); break;
                    default: s.Voxels.Fill(cell, random.Next(2) == 0 ? s.Glass : s.Soil); break;
                }
            }

            while (!(s.Streamer.IsSettled && s.Streamer.IsReady(2, 2) && s.Streamer.IsReady(-2, -2)))
            {
                s.Streamer.PumpVisits(100_000);
            }

            VoxelLightField? light = seed % 2 == 0 ? null : s.Streamer.Light;
            var builder = new CubeSectionBuilder(s.Voxels, looks, light);
            var mesher = new ExpectedMeshes(s.Voxels, looks, light);
            ISectionBuild build = builder.CreateBuild();
            MeshBuffer expected = mesher.Mesh;
            int empty = 0, drawn = 0, stepped = 0;
            for (int i = 0; i < 3 * 3 * 4; i++)
            {
                var at = new SectionPos((i % 3) - 1, (i / 9) - 2, (i / 3 % 3) - 1);
                mesher.Build(at);
                build.Gather(at);
                builder.EndUpdate(); // the copy outlives the update
                build.Build();
                build.Release();
                Assert.True(expected.Opaque.SequenceEqual(build.Mesh.Opaque) && expected.Translucent.SequenceEqual(build.Mesh.Translucent)
                    && expected.Surface.Bytes.SequenceEqual(build.Mesh.Surface.Bytes), $"{at}, seed {seed}");
                bool nothing = expected.IsEmpty;
                bool found = builder.IsEmpty(at);
                Assert.True(nothing || !found, $"{at} is not empty, seed {seed}");
                empty += found ? 1 : 0;
                drawn += nothing ? 0 : 1;
                stepped += expected.Surface.VertexCount > 0 ? 1 : 0;
            }

            Assert.True(drawn > 8 && (seed > 0 || empty > 8), $"{drawn} drawn, {empty} found empty");
            Assert.True(seed == 0 || stepped > 8, $"{stepped} with steps");
        }
    }

    [Test]
    public void EnclosedLandIsEmpty()
    {
        CheckEnclosed(s => (s.Loam, s.Loam));
        CheckEnclosed(s => (s.Rock, s.Rock));
        CheckEnclosed(s => (s.Rock, s.Loam));
        CheckEnclosed(s => (s.Loam, s.Rock));
        CheckEnclosed(s => (s.Soil, s.Soil), smooth: true);
        CheckEnclosed(s => (s.Rock, s.Soil), smooth: true);
        CheckEnclosed(s => (s.Soil, s.Loam), smooth: true);
    }

    private static void CheckEnclosed(Func<ViewStage, (MaterialId Inside, MaterialId Around)> choose, bool smooth = false)
    {
        using var s = new ViewStage(smooth: smooth);
        (MaterialId inside, MaterialId around) = choose(s);
        for (int i = 0; i < 48 * 48; i++)
        {
            int x = (i % 48) - 16, z = (i / 48) - 16;
            s.Voxels.SetColumn(x, z, [TerrainSpan.Make(-32, 32, x >> 4 == 0 && z >> 4 == 0 ? inside : around, default)]);
        }

        s.Open(s.Dark);
        s.Complete();
        var builder = new CubeSectionBuilder(s.Voxels, s.Dark, null);
        Assert.True(builder.IsEmpty(new SectionPos(0, 0, 0)), "all neighbours are full");
        Assert.False(builder.IsEmpty(new SectionPos(0, 1, 0)), "the top of the world is open");
        builder.EndUpdate();
        s.Voxels.SetColumn(16, 8, [TerrainSpan.Make(-32, 9, s.Loam, default).WithFill(200), TerrainSpan.Make(10, 32, s.Loam, default)]);
        Assert.False(builder.IsEmpty(new SectionPos(0, 0, 0)), "a gap in the next column shows a side");
        builder.EndUpdate();
        s.Complete();
        s.CheckMeshes(s.Dark);
    }

    [Test]
    public void EditsAfterGatherDoNotReachTheMesh()
    {
        using var s = new ViewStage();
        s.Open(s.Dark);
        s.Complete();
        var builder = new CubeSectionBuilder(s.Voxels, s.Dark, null);
        ISectionBuild build = builder.CreateBuild();
        var expected = new MeshBuffer();
        new SectionMesher(s.Voxels, ViewStage.Layout, s.Dark.Appearance).Build(0, 0, 0, expected);
        build.Gather(new SectionPos(0, 0, 0));
        s.Voxels.Fill(new Int3(8, 14, 8), s.Rock);
        build.Build();
        build.Release();
        Assert.True(expected.Opaque.SequenceEqual(build.Mesh.Opaque));
        builder.EndUpdate();
        build.Gather(new SectionPos(0, 0, 0));
        build.Build();
        build.Release();
        Assert.False(expected.Opaque.SequenceEqual(build.Mesh.Opaque));
    }

    /// <summary>Like the looks of the stage, with a plant for every object.</summary>
    private static BlockLooks LooksOf(ViewStage s) => new((in CellInfo c) =>
        c.ObjectId != 0 ? new VoxelAppearance(VoxelRenderMode.Cross, 1, 1, 1) : s.Looks.Appearance(in c));
}

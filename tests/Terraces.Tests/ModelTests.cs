using System;
using System.Linq;
using RedStrata.Assets;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;

namespace Terraces.Tests;

/// <summary>The build cooks the models into the pak that the game opens.</summary>
public sealed class ModelTests
{
    [Test]
    public void EveryKindHasAModelThatFitsItsFootprint()
    {
        using AssetPack pack = TestLand.OpenPack();
        foreach (BuildingKind kind in BuildingKind.All)
        {
            MeshAsset asset = pack.LoadMesh(kind.Model);
            Aabb model = asset.Bounds, floor = asset.Solids[0];
            Assert.Equal(new Double3(kind.Width, 0, kind.Depth), new Double3(floor.Size.X, 0, floor.Size.Z), $"the floor of {kind.Name}");
            Assert.True(Math.Max(kind.Width, kind.Depth) <= BuildingKind.MaxSide, kind.Name);
            Assert.True(model.Min.X >= floor.Min.X && model.Max.X <= floor.Max.X && model.Min.Z >= floor.Min.Z && model.Max.Z <= floor.Max.Z,
                $"{kind.Name} is {model} on {floor}");
            Assert.Near(model.Max.Y, asset.Solids.ToArray().Max(box => box.Max.Y), 0.6, $"the height of {kind.Name}");
        }
    }

    [Test]
    public void ThePackHasCutoutAndDoubleSidedParts()
    {
        using AssetPack pack = TestLand.OpenPack();
        MeshAsset tree = pack.LoadMesh("models/tree.glb"), stall = pack.LoadMesh("models/stall.glb");
        Assert.Equal((2, true), (tree.Submeshes.Length, tree.BaseColorTexture is not null));
        Assert.True(tree.Submeshes[1] is { AlphaCutoff: > 0, DoubleSided: false }, "leaves");
        Assert.True(stall.Submeshes[1] is { AlphaCutoff: 0, DoubleSided: true }, "cloth");
    }
}

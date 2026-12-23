using RedStrata.Core.Mathematics;
using RedStrata.Gameplay;
using RedStrata.Physics.Character;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace Delve.Game;

/// <summary>Terrain queries needed by mobs and drops. Implemented over a hosted world, or by a fake in tests.</summary>
public interface IMobTerrain
{
    /// <summary>True when the cell blocks movement. Unloaded cells count as solid.</summary>
    bool IsSolid(int x, int y, int z);

    /// <summary>True when the cell holds water or lava.</summary>
    bool IsFluid(int x, int y, int z);

    /// <summary>Light of a cell, 0 to 15 each. False: not known yet, so nothing may be decided from it.</summary>
    bool TryGetLight(int x, int y, int z, out int sky, out int block);

    /// <summary>Y of the first air cell above the highest solid cell of the column, or int.MinValue when there is none.</summary>
    int SurfaceY(int x, int z);

    /// <summary>True when the cell holds lava. Default: no lava.</summary>
    bool IsLava(int x, int y, int z) => false;

    /// <summary>True when the cell is a grass block. Default: any solid cell.</summary>
    bool IsGrass(int x, int y, int z) => IsSolid(x, y, z);

    /// <summary>Creates the mover for one kind of body in this terrain.</summary>
    BodyMover CreateMover(BodySettings settings);
}

/// <summary>Terrain adapter over a <see cref="GameWorld"/>.</summary>
internal sealed class HostedMobTerrain : IMobTerrain
{
    private const int ScanTop = 160;
    private const int ScanBottom = -96;

    private readonly MaterialRegistry _materials;
    private readonly MaterialId _lava;
    private readonly MaterialId _grass;
    private readonly bool _hasLava;
    private readonly bool _hasGrass;

    public HostedMobTerrain(GameWorld world)
    {
        World = world;
        _materials = world.Voxels.Materials;
        _hasLava = _materials.TryGetMaterial("lava", out _lava);
        _hasGrass = _materials.TryGetMaterial("grass", out _grass);
    }

    public GameWorld World { get; }

    private bool Loaded(int x, int z) => World.Hosted.IsRegionResident(WorldLayout.RegionOfCell(x, z));

    public bool IsSolid(int x, int y, int z)
    {
        if (!Loaded(x, z))
        {
            return true;
        }
        CellInfo c = World.Voxels.Cell(new Int3(x, y, z));
        return _materials.HasCollision(c.Material);
    }

    public bool IsFluid(int x, int y, int z)
    {
        if (!Loaded(x, z))
        {
            return false;
        }
        CellInfo c = World.Voxels.Cell(new Int3(x, y, z));
        return !c.Fluid.IsAir || _materials.IsFluid(c.Material);
    }

    public bool IsLava(int x, int y, int z)
    {
        if (!_hasLava || !Loaded(x, z))
        {
            return false;
        }
        CellInfo c = World.Voxels.Cell(new Int3(x, y, z));
        return c.Fluid == _lava || c.Material == _lava;
    }

    public bool IsGrass(int x, int y, int z)
    {
        if (!_hasGrass || !Loaded(x, z))
        {
            return false;
        }
        return World.Voxels.Cell(new Int3(x, y, z)).Material == _grass;
    }

    public BodyMover CreateMover(BodySettings settings) => World.CreateMover(settings);

    public bool TryGetLight(int x, int y, int z, out int sky, out int block) =>
        World.Columns.TryGetLight(new Int3(x, y, z), out sky, out block);

    public int SurfaceY(int x, int z)
    {
        if (!Loaded(x, z))
        {
            return int.MinValue;
        }
        for (int y = ScanTop; y >= ScanBottom; y--)
        {
            if (IsSolid(x, y, z))
            {
                return y + 1;
            }
        }
        return int.MinValue;
    }
}

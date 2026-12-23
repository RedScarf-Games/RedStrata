using RedStrata.Core.Mathematics;
using RedStrata.Gameplay;
using RedStrata.Hosting;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace Terraces;

/// <summary>Why a building cannot stand at a place.</summary>
public enum Refusal
{
    None,
    NoLand,
    Building,
    Road,
    Water,
    Steep,
}

/// <summary>The rules of building: where a building may stand, and what happens to the land under it.</summary>
public sealed class Builder(GameWorld world, History history, Buildings buildings, Roads roads, Water water, MaterialId fill)
{
    /// <summary>Largest difference of heights under a building, in metres.</summary>
    public const double MaxSlope = 4;

    /// <summary>
    /// The building of a kind with a column in its middle, and why it cannot be there. It stands half way between the lowest and the highest
    /// ground under it, on a half metre.
    /// </summary>
    public Refusal Plan(int kind, int x, int z, int turns, out Building plan)
    {
        plan = Building.Around(kind, x, z, turns);

        // A building is loaded with the region of its lowest column, and it may reach from there into this place.
        const int side = BuildingKind.MaxSide;
        AreaLoad area = world.Hosted.EnsureAreaLoaded(plan.X - side, plan.Z - side, plan.X + plan.Width - 1, plan.Z + plan.Depth - 1);
        return area == AreaLoad.Loaded ? Check(world.Voxels, buildings, roads, water, ref plan) : Refusal.NoLand;
    }

    /// <summary>The part of <see cref="Plan"/> for land that is there. It also gives the plan its level.</summary>
    public static Refusal Check(VoxelWorld voxels, Buildings buildings, Roads roads, Water water, ref Building plan)
    {
        (int maxX, int maxZ) = (plan.X + plan.Width - 1, plan.Z + plan.Depth - 1);
        if (!Heights.TryGetRange(voxels, plan.X, plan.Z, plan.Width, plan.Depth, out Fixed low, out Fixed high)) return Refusal.NoLand;

        const int halfMetre = Fixed.UnitsPerMetre / 2;
        plan = plan with { Level = new Fixed(MathX.FloorDiv(low.Raw + high.Raw + halfMetre, 2 * halfMetre) * halfMetre) };
        if (!buildings.IsFree(plan.X, plan.Z, plan.Width, plan.Depth)) return Refusal.Building;
        for (int cz = plan.Z; cz <= maxZ; cz++)
        {
            for (int cx = plan.X; cx <= maxX; cx++)
            {
                if (roads[cx, cz]) return Refusal.Road;
                if (water.DepthAt(cx, cz) >= Water.Visible || water.SourceAt(cx, cz) != Source.None) return Refusal.Water;
            }
        }

        return (high - low).Metres > MaxSlope ? Refusal.Steep : Refusal.None;
    }

    /// <summary>Levels the land and puts up what <see cref="Plan"/> allowed.</summary>
    public void Build(in Building plan)
    {
        // Smooth ground slopes from its middle to the columns around it, so one more column on each side keeps the floor level up to the walls.
        int margin = world.Voxels.Materials.HasSmooth ? 1 : 0;
        history.Begin();
        for (int z = plan.Z - margin; z < plan.Z + plan.Depth + margin; z++)
        {
            for (int x = plan.X - margin; x < plan.X + plan.Width + margin; x++)
            {
                if (buildings.IsFree(x, z, 1, 1)) history.SetSurface(x, z, plan.Level, fill);
            }
        }

        history.Build(plan);
        history.End();
    }

    /// <summary>Removes a building. The land stays level.</summary>
    public void Remove(in Building building)
    {
        history.Begin();
        history.Remove(building);
        history.End();
    }
}

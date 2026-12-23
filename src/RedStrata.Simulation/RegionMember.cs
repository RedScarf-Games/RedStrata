using RedStrata.Core.Mathematics;

namespace RedStrata.Simulation;

/// <summary>Tags an entity as belonging to a region, so region activity can freeze or wake it.</summary>
public struct RegionMember
{
    /// <summary>Region the entity belongs to.</summary>
    public RegionPos Pos;
}

using RedStrata.Core.Mathematics;

namespace RedStrata.Entities.Spatial;

/// <summary>
/// Callback for bucket iteration on <see cref="SpatialIndex"/>. Implement as a struct so that
/// passing it by <c>ref</c> does not allocate. Visitors must not mutate the index they visit.
/// </summary>
public interface ISpatialVisitor
{
    /// <summary>Visits one entry. Return <c>false</c> to stop the iteration.</summary>
    /// <param name="id">Entry id.</param>
    /// <param name="position">Entry position.</param>
    bool Visit(ulong id, Double3 position);
}

using System.Collections.Generic;
using RedStrata.Core.Mathematics;

namespace RedStrata.Physics.Tests;

/// <summary>Allocation-free test collision source made of fixed solid boxes.</summary>
internal sealed class BoxSource : ICollisionSource
{
    private readonly Aabb[] _boxes;

    public BoxSource(params Aabb[] boxes) => _boxes = boxes;

    public void CollectBoxes(in Aabb region, List<Aabb> into)
    {
        for (int i = 0; i < _boxes.Length; i++)
        {
            if (_boxes[i].Intersects(region)) into.Add(_boxes[i]);
        }
    }
}

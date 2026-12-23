using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Physics;
using RedStrata.Physics.Collision;
using RedStrata.Physics.Queries;
using RedStrata.Testing;

namespace RedStrata.Physics.Tests;

public sealed class SweepTests
{
    private static readonly Aabb Floor = new Aabb(new Double3(-20, -1, -20), new Double3(20, 0, 20));

    [Test]
    public void FallingBoxLandsOnFloor()
    {
        var scratch = new List<Aabb>();
        var box = Aabb.FromFeet(new Double3(0, 3, 0), 0.6, 1.8);
        SweepResult r = VoxelSweep.Move(box, new Double3(0, -5, 0), new BoxSource(Floor), scratch);
        Assert.True(r.HitY, "floor must block the fall");
        Assert.Near(-3, r.Moved.Y, 1e-6, "box should stop on the floor top");
        Assert.True(!r.HitX && !r.HitZ, "vertical move must not report horizontal hits");
    }

    [Test]
    public void HorizontalMoveIsBlockedByWall()
    {
        var scratch = new List<Aabb>();
        var wall = new Aabb(new Double3(2, 0, -5), new Double3(3, 3, 5));
        var box = Aabb.FromFeet(new Double3(0, 0, 0), 0.6, 1.8);
        SweepResult r = VoxelSweep.Move(box, new Double3(5, 0, 0), new BoxSource(wall), scratch);
        Assert.True(r.HitX, "wall must block +X");
        Assert.Near(2, box.Max.X + r.Moved.X, 1e-6, "box +X face should stop at the wall face");
    }

    [Test]
    public void SubSteppingPreventsTunnellingThroughThinWall()
    {
        var scratch = new List<Aabb>();
        var wall = new Aabb(new Double3(10, -5, -5), new Double3(10.2, 5, 5));
        var box = Aabb.FromFeet(new Double3(0, 0, 0), 0.6, 1.8);
        // One 200 m/s step at 1/240 s covers 0.83 m; a single unsplit sweep would still hit,
        // but this checks a 40 m move, which must stop at the wall.
        SweepResult r = VoxelSweep.Move(box, new Double3(40, 0, 0), new BoxSource(wall), scratch);
        Assert.True(r.HitX, "wall must block a long move");
        Assert.True(box.Max.X + r.Moved.X <= 10 + 1e-6, "box must not pass the wall plane");
    }

    [Test]
    public void RaycastReportsEntryFaceAndNegativeCoordinates()
    {
        var scratch = new List<Aabb>();
        var box = new Aabb(new Double3(-5, -5, -5), new Double3(-4, -4, -4));
        var src = new BoxSource(box);

        Assert.True(SpatialQueries.Raycast(new Double3(-10, -4.5, -4.5), new Double3(1, 0, 0), 20, src, scratch, out RayHit hit),
            "ray from -X must hit");
        Assert.Near(5, hit.Distance, 1e-6, "distance from origin to -X face");
        Assert.Near(-1, hit.Normal.X, 1e-9, "-X face normal points back toward the ray");
        Assert.Near(-5, hit.Point.X, 1e-6, "hit point on the -X face");

        Assert.True(SpatialQueries.Raycast(new Double3(0, -4.5, -4.5), new Double3(-1, 0, 0), 20, src, scratch, out hit),
            "ray from +X must hit");
        Assert.Near(4, hit.Distance, 1e-6, "distance to +X face at x = -4");
        Assert.Near(1, hit.Normal.X, 1e-9, "+X face normal");
        Assert.Near(-4, hit.Point.X, 1e-6, "hit point on the +X face");

        Assert.True(SpatialQueries.Raycast(new Double3(-4.5, 0, -4.5), new Double3(0, -1, 0), 20, src, scratch, out hit),
            "ray from above must hit");
        Assert.Near(4, hit.Distance, 1e-6, "distance to top face");
        Assert.Near(1, hit.Normal.Y, 1e-9, "top face normal");

        Assert.True(!SpatialQueries.Raycast(new Double3(0, 0, 0), new Double3(1, 0, 0), 20, src, scratch, out _),
            "ray pointing away must miss");
    }

    [Test]
    public void OverlapBoxDetectsSolid()
    {
        var scratch = new List<Aabb>();
        var src = new BoxSource(new Aabb(new Double3(-5, -5, -5), new Double3(-4, -4, -4)));
        Assert.True(SpatialQueries.OverlapBox(new Aabb(new Double3(-4.5, -4.5, -4.5), new Double3(-3.5, -3.5, -3.5)), src, scratch));
        Assert.True(!SpatialQueries.OverlapBox(new Aabb(new Double3(0, 0, 0), new Double3(1, 1, 1)), src, scratch));
    }
}

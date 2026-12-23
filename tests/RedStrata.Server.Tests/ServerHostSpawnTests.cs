using System;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Testing;
using RedStrata.World;

namespace RedStrata.Server.Tests;

/// <summary>Checks that joining players spawn on the terrain surface.</summary>
public sealed class ServerHostSpawnTests
{
    /// <summary>A joining player spawns within 2 m above the server terrain at its column.</summary>
    [Test]
    public void ServerHostSpawnOnSurface()
    {
        string root = ServerGameRig.NewRoot();
        ServerGameRig.SeedSlab(root, -8, 8, 40, 50, -8, 8);
        using var h = new ServerGameHarness(root: root);
        h.Module.SurfaceSpawn = true;
        var c = h.AddClient("alice", 5000);
        ServerGameTests.JoinUntilReady(h, c);
        h.Step(5);
        Entity e = ServerGameTests.EntityFor(c, c.Session.Welcome.NetId);
        Assert.True(c.Entities.TryGet(e, out ServerGamePos p), "position component missing");

        var layout = h.Server.Voxels.Layout;
        int cx = (int)Math.Floor(p.X);
        int cz = (int)Math.Floor(p.Z);
        int top = int.MinValue;
        for (int y = layout.MaxY - 1; y >= layout.MinY; y--)
        {
            if (h.Server.Voxels.Solid(new Int3(cx, y, cz))) { top = y; break; }
        }
        Assert.True(top != int.MinValue, "no terrain under spawn column");
        double gap = p.Y - (top + 1);
        Assert.True(gap >= 0.0 && gap <= 2.0, "spawn height " + p.Y + " not within 2 m of surface " + (top + 1));
    }
}

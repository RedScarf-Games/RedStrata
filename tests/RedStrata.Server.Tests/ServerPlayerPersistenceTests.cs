using System;
using System.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Hosting;
using RedStrata.Testing;
using RedStrata.World;

namespace RedStrata.Server.Tests;

/// <summary>Player state survives a server restart without a duplicate entity on rejoin.</summary>
public sealed class ServerPlayerPersistenceTests
{
    /// <summary>Returns the first player entity with a position component on the server, or fails.</summary>
    private static Entity FindPlayer(ServerGameHarness h, out ServerGamePos pos, out int count)
    {
        Entity found = default;
        pos = default;
        count = 0;
        foreach (var row in h.Server.Entities.Query().Read<ServerGamePos>().Build().Each<ServerGamePos>())
        {
            if (count == 0)
            {
                found = row.Entity;
                pos = h.Server.Entities.Get<ServerGamePos>(row.Entity);
            }
            count++;
        }
        return found;
    }

    /// <summary>A moved player rejoins after restart at the saved position with exactly one entity.</summary>
    [Test]
    public void ServerPlayerPersistence_RejoinAfterRestart()
    {
        string root = ServerGameRig.NewRoot();
        var target = new Double3(ServerGameRig.Spawn.X + 5, ServerGameRig.Spawn.Y, ServerGameRig.Spawn.Z + 3);

        using (var h1 = new ServerGameHarness(root: root))
        {
            var c1 = h1.AddClient("alice", 5000);
            ServerGameTests.JoinUntilReady(h1, c1);
            Entity e = FindPlayer(h1, out _, out int n1);
            Assert.Equal(1, n1);
            h1.Server.Entities.Set(e, new ServerGamePos { X = target.X, Y = target.Y, Z = target.Z });
            h1.Step(5);
            h1.Server.SaveAll();
        }

        using var h2 = new ServerGameHarness(root: root);
        var c2 = h2.AddClient("alice", 5001);
        ServerGameTests.JoinUntilReady(h2, c2);
        h2.Step(5);

        FindPlayer(h2, out ServerGamePos pos, out int count);
        Assert.Equal(1, count);
        Assert.Near(target.X, pos.X, 0.01);
        Assert.Near(target.Y, pos.Y, 0.01);
        Assert.Near(target.Z, pos.Z, 0.01);
    }

    /// <summary>A player record that cannot be written costs neither the world its save nor the directory its lock.</summary>
    [Test]
    public void ServerPlayerPersistence_FailedRecordDoesNotLoseTheWorld()
    {
        string root = ServerGameRig.NewRoot();
        var cell = new Int3(3, 40, 3);
        var files = new RefusingFileSystem();
        MaterialRegistry materials = ServerGameRig.CreateMaterials(out BlockStateId stone);
        HostedWorldOptions options = ServerGameRig.HostedOptions(root, ServerGameRig.CreateCodecs(), materials, false) with { FileSystem = files };
        var h1 = new ServerGameHarness(world: options);
        ServerGameTests.JoinUntilReady(h1, h1.AddClient("alice", 5000));
        h1.Server.Context.World.EnsureLoaded(cell);
        h1.Server.Context.World.Voxels.SetBlock(cell, stone);
        files.Refuse = static path => path.Contains("player_", StringComparison.Ordinal);
        Assert.Throws<IOException>(h1.Server.Shutdown);

        MaterialRegistry again = ServerGameRig.CreateMaterials(out _);
        using var h2 = new ServerGameHarness(world: ServerGameRig.HostedOptions(root, ServerGameRig.CreateCodecs(), again, false));
        h2.Server.Context.World.EnsureLoaded(cell);
        Assert.Equal(stone, h2.Server.Context.World.Voxels.Cell(cell).Block);
    }
}

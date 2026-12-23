using System;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;

namespace RedStrata.Server.Tests;

/// <summary>Tests that hosted world services are reachable from <see cref="IGameModule.Register"/>.</summary>
public sealed class ServerRegisterServicesTests
{
    /// <summary>Module that reads world services during Register and records what it saw.</summary>
    private sealed class ProbeModule : IGameModule
    {
        public bool SawVoxels { get; private set; }
        public bool SawCollision { get; private set; }
        public bool SawEntities { get; private set; }
        public bool SawFluids { get; private set; }
        public bool SawMaterials { get; private set; }
        public int VoxelReadResult { get; private set; } = -1;

        public void Register(GameServerContext ctx)
        {
            SawVoxels = ctx.Voxels != null;
            SawCollision = ctx.Collision != null;
            SawEntities = ctx.Entities != null;
            SawFluids = ctx.Fluids != null;
            SawMaterials = ctx.Materials != null;
            // Reading a voxel during Register must work, not just hold a reference.
            var voxels = ctx.Voxels ?? throw new InvalidOperationException("Voxels null during Register");
            VoxelReadResult = voxels.Cell(new Int3(0, 0, 0)).Block.IsNone ? 0 : 1;
        }
    }

    [Test]
    public void ModuleCanReadVoxelAndCollisionServicesDuringRegister()
    {
        var probe = new ProbeModule();
        using var harness = new ServerGameHarness(extraModules: new IGameModule[] { probe });
        Assert.True(probe.SawVoxels, "ctx.Voxels should be available during Register");
        Assert.True(probe.SawCollision, "ctx.Collision should be available during Register");
        Assert.True(probe.SawEntities, "ctx.Entities should be available during Register");
        Assert.True(probe.SawFluids, "ctx.Fluids should be available during Register");
        Assert.True(probe.SawMaterials, "ctx.Materials should be available during Register");
        Assert.Equal(0, probe.VoxelReadResult);
    }

    /// <summary>Module that fails to register.</summary>
    private sealed class FailingModule : IGameModule
    {
        public void Register(GameServerContext ctx) => throw new NotSupportedException("test: module failed");
    }

    [Test]
    public void AModuleFailureIsNotHiddenByClosingTheWorld()
    {
        Assert.Throws<NotSupportedException>(() => new ServerGameHarness(extraModules: new IGameModule[] { new FailingModule() }));
    }
}

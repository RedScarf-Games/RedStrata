using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Simulation;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Hosting.Tests;

/// <summary>Region loads complete before any simulation system observes the entities they contain.</summary>
public static class HostingOrderingTests
{
    /// <summary>Records the number of persistent entities visible to the simulation on each step.</summary>
    internal sealed class RecordingSystem : ISystem
    {
        public readonly List<int> Counts = new List<int>();

        public string Name => "recording";

        public SimPhase Phase => SimPhase.PreSim;

        public void Run(in TickContext ctx)
        {
            int n = 0;
            foreach (var row in ctx.Entities.Query().Read<PersistentId>().Build().Each<PersistentId>())
            {
                n++;
            }

            Counts.Add(n);
        }
    }

    private static string NewRoot()
    {
        return Path.Combine(Path.GetTempPath(), "rs-order-" + Guid.NewGuid().ToString("N"));
    }

    private static HostedWorldOptions OptionsFor(string root)
    {
        HostedWorldOptions baseOptions = HostingPersistenceTests.OptionsForRoot(root);
        return baseOptions with
        {
            RegionOf = static (EntityWorld w, Entity e) =>
                w.Get<PersistentId>(e).Value > 10 ? new RegionPos(4, 0) : new RegionPos(0, 0),
        };
    }

    private static void Focus(HostedWorld world, Int3 cell)
    {
        world.SetFocus(new List<Double3> { new Double3(cell.X, cell.Y, cell.Z) });
    }

    private static void DeleteRoot(string root)
    {
        try
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    /// <summary>Entities in a non-resident region are absent from simulation; moving focus loads them whole before the first step that sees them.</summary>
    [Test]
    public static void RegionEntitiesAppearBeforeSimulationObservesThem()
    {
        string root = NewRoot();
        try
        {
            HostedWorldOptions options = OptionsFor(root);
            var cellA = new Int3(1, 5, 1);
            var cellB = new Int3(560, 5, 1);
            using (var world = new HostedWorld(options))
            {
                Focus(world, cellA);
                for (int i = 0; i < 10; i++)
                {
                    world.Tick();
                }

                world.Voxels.SetBlock(cellA, new BlockStateId(1));
                for (ulong pid = 1; pid <= 3; pid++)
                {
                    Entity e = world.Entities.Create();
                    world.Entities.Add(e, new PersistentId(pid));
                }

                Focus(world, cellB);
                for (int i = 0; i < 10; i++)
                {
                    world.Tick();
                }

                world.Voxels.SetBlock(cellB, new BlockStateId(1));
                for (ulong pid = 11; pid <= 13; pid++)
                {
                    Entity e = world.Entities.Create();
                    world.Entities.Add(e, new PersistentId(pid));
                }
            }

            using (var world = new HostedWorld(options))
            {
                var recorder = new RecordingSystem();
                world.Simulation.Scheduler.Add(recorder);

                Focus(world, cellA);
                for (int i = 0; i < 10; i++)
                {
                    world.Tick();
                }

                Assert.True(recorder.Counts.Count > 0);
                Assert.Equal(3, recorder.Counts[0]);
                for (int i = 0; i < recorder.Counts.Count; i++)
                {
                    Assert.Equal(3, recorder.Counts[i]);
                }

                int mark = recorder.Counts.Count;
                Focus(world, cellB);
                for (int i = 0; i < 10; i++)
                {
                    world.Tick();
                }

                for (int i = mark; i < recorder.Counts.Count; i++)
                {
                    Assert.True(recorder.Counts[i] == 3 || recorder.Counts[i] == 6);
                }

                Assert.Equal(6, recorder.Counts[recorder.Counts.Count - 1]);
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }
}

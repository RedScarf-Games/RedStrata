using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Hosting.Tests;

/// <summary>Cost and result of flowing water under edits. Compare the printed hash and time between two builds.</summary>
public static class FluidBench
{
    [Test(Category = "slow")]
    public static void FlowTimings()
    {
        var ticks = new List<double>();
        var edits = new List<double>();
        ulong first = 0;
        int levels = 0;
        for (int round = 0; round < 15; round++)
        {
            string root = Path.Combine(Path.GetTempPath(), "rs-fluid-" + Guid.NewGuid().ToString("N"));
            try
            {
                ulong hash = 0;
                using (var world = new HostedWorld(FormatWorld.Options(root) with { FluidBudget = 4096 }))
                {
                    FormatWorld.LoadAll(world);
                    MaterialId water = FormatWorld.Material(world.Voxels.Materials, "fix:water");
                    MaterialId rock = FormatWorld.Material(world.Voxels.Materials, "fix:rock");
                    for (int i = 0; i < 200; i++) world.FluidSimulator.AddSource(new Int3((i * 37 % 200) - 90, 2 + (i % 9), (i * 53 % 180) - 90), water);
                    world.SetFocus([new Double3(0, 5, 0)]);
                    long inTicks = 0;
                    long inEdits = 0;
                    for (int tick = 0; tick < 400; tick++)
                    {
                        long start = Stopwatch.GetTimestamp();
                        for (int i = 0; i < 50; i++)
                        {
                            ulong roll = Hash64.Mix(Hash64.Mix(5, tick), i);
                            var cell = new Int3((int)(roll % 200) - 90, (int)(roll >> 20) & 3, (int)((roll >> 40) % 180) - 90);
                            if ((roll >> 60) < 8) world.Voxels.Fill(cell, rock);
                            else world.Voxels.Excavate(cell);
                        }

                        long middle = Stopwatch.GetTimestamp();
                        world.Tick();
                        inEdits += middle - start;
                        inTicks += Stopwatch.GetTimestamp() - middle;
                    }

                    if (round > 1)
                    {
                        ticks.Add(inTicks * 1e6 / Stopwatch.Frequency / 400);
                        edits.Add(inEdits * 1e9 / Stopwatch.Frequency / 400 / 50);
                    }

                    levels = world.FluidSimulator.Levels.Count;
                    hash = world.FluidSimulator.Levels.Hash();
                    world.SaveAll();
                }

                // The names hold a hash of the content.
                foreach (string file in Directory.GetFiles(Path.Combine(root, "regions")).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal))
                {
                    foreach (char c in file) hash = Hash64.Mix(hash, c);
                }

                if (round == 0) first = hash;
                Assert.Equal(first, hash, "round " + round);
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        }

        ticks.Sort();
        edits.Sort();
        Console.WriteLine($"{levels} levels, hash {first:x16}, tick {ticks[ticks.Count / 2]:F1} us (best {ticks[0]:F1}), edit {edits[edits.Count / 2]:F0} ns (best {edits[0]:F0})");
    }
}

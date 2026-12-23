#if RS_MEASURE
using System;
using System.IO;
using RedStrata.Gameplay;
using RedStrata.Measurement;
using RedStrata.World;

namespace HelloVoxel.Android;

internal static class SelfCheckRun
{
    public static int Run(string dataDirectory, Action<string> print)
    {
        bool ok = SelfCheck.CompareWorld("hello", Path.Combine(dataDirectory, "selfcheck"), Open, print);
        print("selfcheck result: " + (ok ? "ok" : "DIFFERENT"));
        return ok ? 0 : 1;
    }

    private static CheckedWorld Open(string directory)
    {
        var blocks = new BlockSet();
        var hills = new Hills(blocks);
        MaterialId brick = blocks.Add("hello:brick", 0xB84D38);
        var world = GameWorld.Open(new GameWorldOptions(directory, 1, blocks.Registry, hills) { Layout = new WorldLayout(-32, 64), ViewRadius = 6 });
        return new CheckedWorld(world, [brick], []);
    }
}
#endif

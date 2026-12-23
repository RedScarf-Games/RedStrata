using System;
using System.Diagnostics;
using System.IO;
using Delve.Assets;
using RedStrata.Assets.Pipeline.Cooking;
using RedStrata.Core.Jobs;

namespace Delve.AssetGen;

/// <summary>Generates Delve assets into a directory and optionally cooks them into a pak.</summary>
public static class Program
{
    public static int Main(string[] args)
    {
        string? outDir = null;
        string? pakPath = null;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--out" when i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal):
                    outDir = args[++i];
                    break;
                case "--cook" when i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal):
                    pakPath = args[++i];
                    break;
                case "--help" or "-h":
                    Console.WriteLine("usage: delve-assetgen --out <dir> [--cook <pak path>]");
                    return 0;
                default:
                    Console.Error.WriteLine($"delve-assetgen: bad argument '{args[i]}'");
                    Console.Error.WriteLine("usage: delve-assetgen --out <dir> [--cook <pak path>]");
                    return 2;
            }
        }
        if (string.IsNullOrWhiteSpace(outDir))
        {
            Console.Error.WriteLine("delve-assetgen: --out <dir> is required");
            return 2;
        }

        try
        {
            return Run(outDir, pakPath);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"delve-assetgen: failed: {ex.Message}");
            return 1;
        }
    }

    private static int Run(string outDir, string? pakPath)
    {
        var total = Stopwatch.StartNew();
        var sw = Stopwatch.StartNew();
        DelveAssetSet textures = DelveAssetSet.Build();
        DelveSoundBank sounds = DelveSoundBank.Build();
        Console.WriteLine($"generated {textures.LayerCount} textures, {sounds.Count} sounds in {sw.ElapsedMilliseconds} ms");

        sw.Restart();
        textures.WriteTextures(outDir);
        sounds.WriteSounds(outDir);
        Console.WriteLine($"wrote {outDir} in {sw.ElapsedMilliseconds} ms");

        if (pakPath is not null)
        {
            sw.Restart();
            using var jobs = new JobScheduler(JobScheduler.DefaultWorkerCount, "delve-assetgen");
            var cooker = new AssetCooker(ProcessorRegistry.CreateDefault(), PlatformProfile.Desktop, jobs, null);
            string full = Path.GetFullPath(pakPath);
            CookReport report = cooker.CookToPak(outDir, full);
            if (report.Errors.Count > 0)
            {
                foreach (CookError e in report.Errors)
                {
                    Console.Error.WriteLine($"cook error: {e.Path}: {e.Message}");
                }
                return 1;
            }

            Console.WriteLine($"cooked {report.Assets.Count} assets to {full} ({new FileInfo(full).Length} bytes) in {sw.ElapsedMilliseconds} ms");
        }
        Console.WriteLine($"done in {total.ElapsedMilliseconds} ms");
        return 0;
    }
}

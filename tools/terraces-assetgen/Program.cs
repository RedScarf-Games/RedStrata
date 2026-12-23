using System;
using System.IO;

namespace Terraces.AssetGen;

/// <summary>Writes the models of the sample Terraces: <c>terraces-assetgen &lt;directory&gt;</c>. The same code always gives the same files.</summary>
public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length != 1)
        {
            Console.Error.WriteLine("Usage: terraces-assetgen <directory for the .glb files>");
            return 2;
        }

        Directory.CreateDirectory(args[0]);
        foreach ((string name, GlbModel model) in new[]
        {
            ("house", Buildings.House()), ("barn", Buildings.Barn()), ("stall", Buildings.Stall()), ("garden", Buildings.Garden()),
            ("tree", Nature.Tree()), ("stone", Nature.Stone()), ("spring", Nature.Spring()), ("drain", Nature.Drain()),
        })
        {
            string path = Path.Combine(args[0], name + ".glb");
            File.WriteAllBytes(path, model.ToBytes());
            Console.WriteLine($"{path}: {model.TriangleCount} triangles, {new FileInfo(path).Length} bytes");
        }

        return 0;
    }
}

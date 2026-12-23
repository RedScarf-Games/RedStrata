using System;
using System.IO;
using RedStrata.Core.Mathematics;

namespace RedStrata.Hosting.Tests;

internal static class RegionFiles
{
    /// <summary>The file of the newest save of a region. The one of the save before may be there too.</summary>
    public static string Current(string root, RegionPos pos)
    {
        string[] files = Directory.GetFiles(Path.Combine(root, "regions"), "r." + pos.X + "." + pos.Z + ".*");
        if (files.Length == 0) throw new InvalidOperationException("no file of region " + pos);
        Array.Sort(files, static (a, b) => File.GetLastWriteTimeUtc(b).CompareTo(File.GetLastWriteTimeUtc(a)));
        return files[0];
    }
}

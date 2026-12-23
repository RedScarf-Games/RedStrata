using System;
using System.IO;
using System.Text;
using RedStrata.Core.Mathematics;
using RedStrata.Storage;

namespace RedStrata.Storage.Tests;

/// <summary>Helpers for creating throwaway world directories and payloads.</summary>
internal static class TempWorld
{
    public static string NewRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "rs-storage-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    public static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    public static string Text(byte[]? bytes) => bytes is null ? "<null>" : Encoding.UTF8.GetString(bytes);

    public static WorldSnapshot RegionSnapshot(RegionPos pos, string text)
    {
        var snap = new WorldSnapshot();
        snap.SetRegion(pos, Bytes(text));
        return snap;
    }
}

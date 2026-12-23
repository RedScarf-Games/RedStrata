using System;
using System.IO;
using System.Text;
using RedStrata.Assets.Images;

namespace Delve.Assets;

/// <summary>All generated Delve textures as one RGBA8 array in atlas order.</summary>
public sealed class DelveAssetSet
{
    private const int LayerBytes = DelveAtlas.Size * DelveAtlas.Size * 4;

    /// <summary>LayerCount x 16 x 16 x 4 bytes.</summary>
    public byte[] Rgba { get; }

    public int LayerCount => DelveAtlas.Layers.Length;

    private DelveAssetSet(byte[] rgba) => Rgba = rgba;

    /// <summary>Paints every layer deterministically.</summary>
    public static DelveAssetSet Build()
    {
        string[] layers = DelveAtlas.Layers;
        var data = new byte[layers.Length * LayerBytes];
        for (int i = 0; i < layers.Length; i++)
        {
            TexturePainter.Paint(layers[i]).CopyTo(data, i * LayerBytes);
        }
        return new DelveAssetSet(data);
    }

    public ReadOnlySpan<byte> Layer(int i) => new(Rgba, i * LayerBytes, LayerBytes);

    /// <summary>Writes textures/&lt;name&gt;.png per layer plus textures/atlas.texarray.json under <paramref name="dir"/>.</summary>
    public void WriteTextures(string dir)
    {
        string texDir = Path.Combine(dir, "textures");
        var json = new StringBuilder("{\"layers\":[");
        for (int i = 0; i < LayerCount; i++)
        {
            string name = DelveAtlas.Layers[i];
            string path = Path.Combine(texDir, name.Replace('/', Path.DirectorySeparatorChar) + ".png");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var fs = File.Create(path))
            {
                Png.Write(fs, DelveAtlas.Size, DelveAtlas.Size, Layer(i));
            }
            if (i > 0) json.Append(',');
            json.Append('"').Append(name).Append(".png\"");
        }
        json.Append("],\"srgb\":true}");
        File.WriteAllText(Path.Combine(texDir, "atlas.texarray.json"), json.ToString(), new UTF8Encoding(false));
    }
}

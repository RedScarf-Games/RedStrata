using System.IO;
using System.Text;
using RedStrata.Assets.Images;

namespace RedStrata.Cook;

/// <summary>Generates a small sample source tree (JSON, GLSL, PNG) for smoke testing the cooker.</summary>
internal static class SelfTestSources
{
    /// <summary>Writes the sample sources under <paramref name="dir"/>, creating it if needed.</summary>
    public static void Generate(string dir)
    {
        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(Path.Combine(dir, "data"));
        Directory.CreateDirectory(Path.Combine(dir, "shaders"));
        Directory.CreateDirectory(Path.Combine(dir, "textures"));

        File.WriteAllText(Path.Combine(dir, "data", "sample.json"),
            "{\n  \"name\": \"selftest\",\n  \"values\": [1, 2, 3]\n}\n", new UTF8Encoding(false));

        File.WriteAllText(Path.Combine(dir, "shaders", "basic.glsl"),
            "#version 330 core\nout vec4 fragColor;\nvoid main()\n{\n    fragColor = vec4(1.0);\n}\n",
            new UTF8Encoding(false));

        File.WriteAllBytes(Path.Combine(dir, "textures", "tiny.png"), BuildPng1x1());
    }

    private static byte[] BuildPng1x1()
    {
        var output = new MemoryStream();
        Png.Write(output, 1, 1, [0x80, 0x40, 0xC0, 0xFF]);
        return output.ToArray();
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using RedStrata.Platform;
using RedStrata.Testing;

namespace RedStrata.Render.GL.Tests;

/// <summary>Reads every shader with both headers, for what a strict ES 3.0 compiler refuses and a desktop one lets through.</summary>
public sealed class ShaderHeaderTests
{
    private static readonly (string Name, string Vertex, string Fragment)[] Programs =
    [
        ("voxel", VoxelShaders.VertexSource, VoxelShaders.FragmentSource),
        ("surface", SurfaceShaders.LandVertexSource, Surface(mesh: false)),
        ("scaled surface", SurfaceShaders.ScaledVertexSource, Surface(mesh: false)),
        ("mesh", SurfaceShaders.MeshVertexSource, Surface(mesh: true)),
        ("overlay", VoxelShaders.OverlayVertexSource, VoxelShaders.OverlayFragmentSource),
        ("outline", VoxelShaders.OutlineVertexSource, VoxelShaders.OutlineFragmentSource),
        ("line", VoxelShaders.LineVertexSource, VoxelShaders.OutlineFragmentSource),
        ("entity", EntityShaders.VertexSource, EntityShaders.FragmentSource),
        ("sky", EntityShaders.SkyVertexSource, EntityShaders.SkyFragmentSource),
        ("gradient", EntityShaders.GradientVertexSource, EntityShaders.GradientFragmentSource),
        ("hud", HudRenderer.VertexSource, HudRenderer.FragmentSource),
    ];

    /// <summary>The fragment stage of a material as the compiler sees it: the lines of the other kind of geometry are left out.</summary>
    private static string Surface(bool mesh) => Regex.Replace(
        SurfaceShaders.Preamble + SurfaceShaders.TexturedSource + SurfaceShaders.Epilogue,
        @"^#ifdef RS_MESH\n(.*?)(?:^#else\n(.*?))?^#endif\n",
        m => m.Groups[mesh ? 1 : 2].Value,
        RegexOptions.Multiline | RegexOptions.Singleline);

    [Test]
    public void EveryShaderGetsTheHeaderOfItsContext()
    {
        foreach ((string name, string vertex, string fragment) in Programs)
        {
            foreach (string body in new[] { vertex, fragment })
            {
                Assert.True(!body.Contains("#version") && !body.Contains("precision "), name + " brings its own header");

                string desktop = ShaderProgram.WithHeader(GraphicsProfile.Desktop33, body);
                Assert.Equal("#version 330 core\n" + body, desktop, name);

                string es = ShaderProgram.WithHeader(GraphicsProfile.Es30, body);
                Assert.True(es.StartsWith("#version 300 es\n", StringComparison.Ordinal), name);
                Assert.True(es.EndsWith(body, StringComparison.Ordinal), name);
                foreach (string type in new[] { "float", "int", "sampler2D", "sampler2DArray" })
                {
                    Assert.True(es.Contains($"precision highp {type};\n", StringComparison.Ordinal), $"{name} {type}");
                }
            }
        }
    }

    [Test]
    public void ASourceWithItsOwnVersionStaysAsItIs()
    {
        const string Own = "#version 310 es\nvoid main() {}\n";
        Assert.Equal(Own, ShaderProgram.WithHeader(GraphicsProfile.Es30, Own));
        Assert.Equal(Own, ShaderProgram.WithHeader(GraphicsProfile.Desktop33, Own));
    }

    [Test]
    public void NoShaderUsesWhatEs300DoesNotHave()
    {
        foreach ((string name, string vertex, string fragment) in Programs)
        {
            foreach (string body in new[] { vertex, fragment })
            {
                foreach (string word in new[] { "texture2D", "gl_FragColor", "noperspective", "double", "binding", "sampler1D", "textureQueryLod" })
                {
                    Assert.False(Regex.IsMatch(body, $@"\b{word}\b"), $"{name} uses {word}");
                }
            }

            // ES 3.00 allows a location on vertex inputs and fragment outputs only.
            Assert.False(Regex.IsMatch(vertex, @"layout\s*\([^)]*\)\s*(flat\s+)?out\b"), name + " places a vertex output");
            Assert.False(Regex.IsMatch(fragment, @"layout\s*\([^)]*\)\s*(flat\s+)?in\b"), name + " places a fragment input");
        }
    }

    [Test]
    public void VaryingsMatchAndIntegersAreFlat()
    {
        foreach ((string name, string vertex, string fragment) in Programs)
        {
            Dictionary<string, string> outputs = Varyings(vertex, "out");
            foreach ((string variable, string declaration) in Varyings(fragment, "in"))
            {
                Assert.True(outputs.TryGetValue(variable, out string? written), $"{name}: {variable} is never written");
                Assert.Equal(written, declaration, $"{name}: {variable}");
            }

            foreach (string declaration in outputs.Values)
            {
                Assert.True(!Regex.IsMatch(declaration, @"\b(u?int|[iu]vec[234])\b") || declaration.StartsWith("flat ", StringComparison.Ordinal),
                    $"{name}: {declaration} needs flat");
            }
        }
    }

    /// <summary>Variable name to "flat type" of the global in or out declarations without a location.</summary>
    private static Dictionary<string, string> Varyings(string body, string direction) =>
        Regex.Matches(body, $@"^\s*(flat\s+)?{direction}\s+(\w+)\s+(\w+)\s*;", RegexOptions.Multiline)
            .ToDictionary(m => m.Groups[3].Value, m => (m.Groups[1].Success ? "flat " : "") + m.Groups[2].Value);
}

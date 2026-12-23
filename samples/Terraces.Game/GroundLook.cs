using System;
using RedStrata.Core.Mathematics;
using RedStrata.Render.GL;
using RedStrata.View;
using RedStrata.World;

namespace Terraces;

/// <summary>
/// The look of the ground, in GLSL of the game: colour by material, height lines on the steps, the roads and the brush. The shader colours the
/// columns that the tool would change, so the brush lies on every step of the land.
/// </summary>
public sealed class GroundLook : IDisposable
{
    // position repeats every 1024 m, and so do the brush and the map of the roads: the far land goes without them.
    private const string Glsl = """
        uniform vec3 brush;     // lowest corner x and z, and the level of the tool
        uniform float brushSize; // 0 hides it
        uniform vec4 brushTint; // colour, and 1 for digging, -1 for raising or 0

        float signedHeight(float v) { return v - 1024.0 * floor(v / 1024.0 + 0.5); }

        // One layer for each region of 128 columns.
        bool road(ivec2 column) {
            column &= 1023;
            ivec2 region = column >> 7;
            return texelFetch(uTex1, ivec3(column & 127, region.x + 8 * region.y), 0).r > 0.5;
        }

        void surface(in SurfaceIn s, inout SurfaceOut o) {
            float y = signedHeight(s.position.y);
            float pixel = max(max(fwidth(s.local.x), fwidth(s.local.z)), fwidth(s.local.y));
            vec3 c = texture(uTex0, vec3(0.5, 0.5, float(s.layer))).rgb;
            c *= 0.86 + 0.012 * y; // Lighter on the hills.
            if (s.normal.y < 0.5) {
                // Height lines every half metre. They fade where they would be finer than a pixel.
                float away = abs(fract(y * 2.0 + 0.5) - 0.5) * 0.5;
                c *= 1.0 - 0.25 * (1.0 - smoothstep(0.02, 0.02 + pixel, away)) * clamp(0.25 / pixel - 1.0, 0.0, 1.0);
            } else if (!s.farLand) {
                ivec2 at = ivec2(floor(s.position.xz));
                if (road(at)) {
                    // Darker at the edge.
                    vec2 f = fract(s.position.xz);
                    float edge = 1.0;
                    if (!road(at - ivec2(1, 0))) edge = f.x;
                    if (!road(at + ivec2(1, 0))) edge = min(edge, 1.0 - f.x);
                    if (!road(at - ivec2(0, 1))) edge = min(edge, f.y);
                    if (!road(at + ivec2(0, 1))) edge = min(edge, 1.0 - f.y);
                    c = mix(vec3(0.42, 0.34, 0.25), vec3(0.72, 0.64, 0.51), smoothstep(0.1, 0.16 + pixel, edge));
                }
            }

            // A little into the ground, so that the side of a step belongs to its own column.
            vec3 at = rsDelta(s.position - 0.02 * s.normal, brush);
            if (!s.farLand && min(at.x, at.z) >= 0.0 && max(at.x, at.z) < brushSize) {
                c = mix(c, brushTint.rgb, at.y * brushTint.w > 0.001 ? 0.45 : 0.15);
            }
            o.color = c;
        }
        """;

    /// <summary>Regions along a side of the map of the roads.</summary>
    private const int MapSide = 8;

    private readonly GlTextureArray _colors, _roads;
    private readonly (RegionPos Region, int Version)?[] _shown = new (RegionPos, int)?[MapSide * MapSide];
    private readonly byte[] _pixels = new byte[Roads.Side * Roads.Side];

    public GroundLook(GlApi gl, BlockLooks looks)
    {
        _colors = looks.CreateColorTexture(gl);
        _roads = GlTextureArray.CreateSingleChannel(gl, Roads.Side, Roads.Side, MapSide * MapSide);
        Material = new SurfaceMaterial(gl, "ground", Glsl, opaque: true, _colors, _roads);
    }

    /// <summary>For <see cref="VoxelRenderer.SurfaceMaterial"/> and <see cref="FarTerrain"/>.</summary>
    public SurfaceMaterial Material { get; }

    /// <summary>Shows the brush, and what the tool would change on the way to its level.</summary>
    public void Show(Brush brush, Tool tool, Fixed level)
    {
        Material.SetPosition("brush", new Double3(brush.X, level.Metres, brush.Z));
        Material.Set("brushSize", brush.Size);
        (double r, double g, double b, double side) = tool switch
        {
            Tool.Dig => (1, 0.45, 0.25, 1),
            Tool.Raise => (0.35, 0.75, 1, -1),
            Tool.Road => (1, 0.95, 0.7, 0),
            Tool.Water => (0.2, 0.55, 1, 0),
            _ => (1.0, 0.2, 0.15, 0.0),
        };
        Material.Set("brushTint", r, g, b, side);
    }

    public void HideBrush() => Material.Set("brushSize", 0);

    /// <summary>Copies what has changed of the roads around a point to the graphics card. Call it once per frame.</summary>
    public void ShowRoads(Roads roads, Double3 focus, int radius)
    {
        Int3 at = focus.FloorToCell();
        RegionPos first = WorldLayout.RegionOfCell(at.X - radius, at.Z - radius), last = WorldLayout.RegionOfCell(at.X + radius, at.Z + radius);
        for (int z = first.Z; z <= last.Z; z++)
        {
            for (int x = first.X; x <= last.X; x++)
            {
                var region = new RegionPos(x, z);
                int layer = MathX.FloorMod(x, MapSide) + (MapSide * MathX.FloorMod(z, MapSide));
                if (_shown[layer] == (region, roads.VersionOf(region))) continue;
                _shown[layer] = (region, roads.VersionOf(region));
                ReadOnlySpan<ulong> bits = roads.Of(region);
                for (int i = 0; i < _pixels.Length; i++) _pixels[i] = !bits.IsEmpty && (bits[i / 64] >> (i % 64) & 1) != 0 ? (byte)255 : (byte)0;
                _roads.Upload(layer, 0, _pixels);
            }
        }
    }

    public void Dispose()
    {
        Material.Dispose();
        _roads.Dispose();
        _colors.Dispose();
    }
}

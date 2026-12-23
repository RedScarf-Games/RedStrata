using System;

namespace RedStrata.Render.GL;

/// <summary>GLSL 330 core sources for voxel sections and block outlines.</summary>
internal static class VoxelShaders
{
    // Vertex v2 layout (8 bytes), all integer attributes:
    //   location 0: uvec3 position   u8 x3 @0   (section-local, 0..16)
    //   location 1: uint  packed     u8    @3   bits 0-2 normal, 3-4 AO, 5 cutout, 6 turned, 7 emissive
    //   location 2: uint  layer      u16   @4   texture array layer
    //   location 3: uvec2 light/tint u8 x2 @6   x = sky|block<<4, y = tint index
    /// <summary>Highest tint palette index plus one.</summary>
    public const int TintCount = 16;

    /// <summary>Voxel vertex stage: decodes the v2 vertex, derives UV from position and normal, computes light terms.</summary>
    public const string VertexSource = """
layout(location = 0) in uvec3 aPos;
layout(location = 1) in uint aPacked;
layout(location = 2) in uint aLayer;
layout(location = 3) in uvec2 aLight;
uniform mat4 uView;
uniform mat4 uProj;
uniform vec3 uOffset;
uniform vec4 uFog; // see CameraMatrices.Fog
uniform float uOverlap; // see CameraMatrices.Overlap
flat out uint vLayer;
flat out uint vTint;
flat out uint vFlags;
out vec2 vUv;
out float vSky;
out float vBlock;
out float vShade;
out float vDist;
out vec2 vLevel; // parallel view: the level offset from the focus, which only per pixel gives a round fog on large quads
const float AO[4] = float[4](0.45, 0.65, 0.82, 1.0);
const float FACE[8] = float[8](0.8, 0.8, 1.0, 0.5, 0.65, 0.65, 0.9, 0.9);
void main() {
    vec3 p = vec3(aPos);
    vec4 v = uView * vec4(p + uOffset, 1.0);
    gl_Position = uProj * v;
    uint n = aPacked & 7u;
    // A part of a pixel outward, or rounding leaves pixels free where a corner lies on the edge of a larger quad. Quads have four vertices
    // each in the buffer; a turned one starts at its second corner. Texture, light and fog stay with the true corners, or the texture
    // would start again in the overlap.
    uint k = (uint(gl_VertexID) + ((aPacked >> 6) & 1u)) & 3u;
    vec2 s = vec2(float((k + 1u) & 2u), float(k & 2u)) - 1.0;
    if ((n & 1u) != 0u) s = s.yx;
    vec3 outward = n < 2u ? vec3(0.0, s) : n < 4u ? vec3(s.y, 0.0, s.x) : n < 6u ? vec3(s, 0.0) : vec3(0.0);
    outward *= uOverlap * gl_Position.w;
    gl_Position += uProj * (uView * vec4(outward, 0.0));
    vDist = uFog.w > 0.5 ? 0.0 : length(v.xyz);
    vLevel = uFog.w > 0.5 ? (p.xz + uOffset.xz - uFog.xy) * uFog.z : vec2(0.0);
    p -= outward * 0.125; // rounding must not start it again either
    vUv = n < 2u ? vec2(p.z, 16.0 - p.y) : n < 4u ? p.xz : vec2(p.x, 16.0 - p.y); // 1 position unit = 1 block = 1 texture repeat
    vLayer = aLayer;
    vTint = aLight.y & 15u;
    vFlags = (aPacked >> 5) & 5u;
    vSky = float(aLight.x & 15u) / 15.0;
    vBlock = float((aLight.x >> 4) & 15u) / 15.0;
    vShade = FACE[n] * AO[(aPacked >> 3) & 3u];
}
""";

    /// <summary>Voxel fragment stage: texture array sample, tint, light, emissive and linear fog.</summary>
    public const string FragmentSource = """
flat in uint vLayer;
flat in uint vTint;
flat in uint vFlags;
in vec2 vUv;
in float vSky;
in float vBlock;
in float vShade;
in float vDist;
in vec2 vLevel;
uniform sampler2DArray uAtlas;
uniform vec3 uTint[16];
uniform vec3 uSky;
uniform vec3 uBlockColor;
uniform float uMinLight;
uniform float uDaylight;
uniform float uFogStart;
uniform float uFogEnd;
uniform float uAlpha;
out vec4 fragColor;
void main() {
    // Layer 65535 marks a block without a look (BlockLooks in RedStrata.View).
    vec4 tex = vLayer == 65535u ? vec4(1.0, 0.0, 1.0, 1.0) : texture(uAtlas, vec3(vUv, float(vLayer)));
    if ((vFlags & 1u) != 0u && tex.a < 0.5) discard;
    vec3 col = tex.rgb * uTint[vTint];
    if ((vFlags & 4u) == 0u) {
        vec3 l = max(vec3(vSky * uDaylight), vBlock * uBlockColor);
        l = pow(l, vec3(1.4));
        l = max(l, vec3(uMinLight));
        col *= l * vShade;
    }
    float f = clamp((uFogEnd - vDist - length(vLevel)) / (uFogEnd - uFogStart), 0.0, 1.0);
    col = mix(uSky, col, f);
    float a = (vFlags & 1u) != 0u ? 1.0 : tex.a * uAlpha;
    fragColor = vec4(col, a);
}
""";

    /// <summary>Block overlay vertex stage: cube generated from gl_VertexID, UV in block units.</summary>
    public const string OverlayVertexSource = """
uniform mat4 uView;
uniform mat4 uProj;
uniform vec3 uOffset;
out vec2 vUv;
const vec2 Q[6] = vec2[6](vec2(0,0), vec2(1,0), vec2(1,1), vec2(0,0), vec2(1,1), vec2(0,1));
void main() {
    int face = gl_VertexID / 6;
    vec2 q = Q[gl_VertexID % 6];
    float s = float(face & 1);
    vec3 c;
    if (face < 2) c = vec3(s, q.y, q.x);
    else if (face < 4) c = vec3(q.x, s, q.y);
    else c = vec3(q.x, q.y, s);
    vUv = vec2(q.x, face < 4 && face >= 2 ? q.y : 1.0 - q.y);
    vec3 p = c * 1.004 - 0.002 + uOffset;
    gl_Position = uProj * (uView * vec4(p, 1.0));
}
""";

    /// <summary>Block overlay fragment stage: textured layer with constant alpha.</summary>
    public const string OverlayFragmentSource = """
in vec2 vUv;
uniform sampler2DArray uAtlas;
uniform float uLayer;
uniform float uAlpha;
out vec4 fragColor;
void main() {
    vec4 t = texture(uAtlas, vec3(vUv, uLayer));
    if (t.a < 0.02) discard;
    fragColor = vec4(t.rgb, t.a * uAlpha);
}
""";

    /// <summary>The unpacked fields of one v2 voxel vertex, matching the table in the design.</summary>
    public readonly record struct DecodedVertex(
        int X, int Y, int Z, int Normal, int Ao, bool Cutout, bool Emissive, int Layer, int Sky, int Block, int Tint, bool Turned = false);

    /// <summary>Unpacks an 8-byte v2 vertex.</summary>
    public static DecodedVertex DecodeVertex(ReadOnlySpan<byte> v)
    {
        if (v.Length < 8)
        {
            throw new ArgumentException("A v2 vertex is 8 bytes.", nameof(v));
        }
        byte packed = v[3];
        return new DecodedVertex(v[0], v[1], v[2], packed & 7, (packed >> 3) & 3, (packed & 32) != 0, (packed & 128) != 0,
            v[4] | (v[5] << 8), v[6] & 15, v[6] >> 4, v[7] & 15, (packed & 64) != 0);
    }

    /// <summary>Packs a v2 vertex into <paramref name="dest"/> (at least 8 bytes).</summary>
    public static void EncodeVertex(Span<byte> dest, in DecodedVertex d)
    {
        dest[0] = (byte)d.X;
        dest[1] = (byte)d.Y;
        dest[2] = (byte)d.Z;
        dest[3] = (byte)((d.Normal & 7) | ((d.Ao & 3) << 3) | (d.Cutout ? 32 : 0) | (d.Turned ? 64 : 0) | (d.Emissive ? 128 : 0));
        dest[4] = (byte)d.Layer;
        dest[5] = (byte)(d.Layer >> 8);
        dest[6] = (byte)((d.Sky & 15) | ((d.Block & 15) << 4));
        dest[7] = (byte)(d.Tint & 15);
    }

    /// <summary>Block outline vertex stage: unit cube edges expanded slightly, placed relative to the eye.</summary>
    public const string OutlineVertexSource = """
layout(location = 0) in vec3 aPos;
uniform mat4 uView;
uniform mat4 uProj;
uniform vec3 uOffset;
void main() {
    vec3 p = aPos * 1.004 - 0.002 + uOffset;
    gl_Position = uProj * (uView * vec4(p, 1.0));
}
""";

    /// <summary>
    /// Vertex stage of <see cref="LineRenderer"/>: points relative to the eye, moved towards it along their line of sight, so that they keep
    /// their place on the screen and win against the surface that they lie on.
    /// </summary>
    public const string LineVertexSource = """
layout(location = 0) in vec3 aPos;
uniform mat4 uView;
uniform mat4 uProj;
uniform float uPull;     // metres
uniform float uParallel; // 1 in a parallel view
void main() {
    vec4 v = uView * vec4(aPos, 1.0);
    if (uParallel > 0.5) v.z += uPull;
    else v.xyz *= max(0.999 - uPull / max(length(v.xyz), 0.001), 0.5); // and a thousandth of the distance, for far lines
    gl_Position = uProj * v;
}
""";

    /// <summary>Block outline and line fragment stage: flat colour.</summary>
    public const string OutlineFragmentSource = """
uniform vec4 uColor;
out vec4 fragColor;
void main() {
    fragColor = uColor;
}
""";
}

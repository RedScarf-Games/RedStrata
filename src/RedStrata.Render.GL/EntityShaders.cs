namespace RedStrata.Render.GL;

/// <summary>GLSL sources for entities, sky billboards and the sky gradient.</summary>
internal static class EntityShaders
{
    /// <summary>Entity vertex stage: camera-relative position, rotation-only view.</summary>
    public const string VertexSource = """
layout(location = 0) in vec3 aPos;
layout(location = 1) in vec2 aUv;
layout(location = 2) in vec3 aInfo; // layer, shade, flash
uniform mat4 uView;
uniform mat4 uProj;
uniform vec4 uFog; // see CameraMatrices.Fog
out vec2 vUv;
flat out float vLayer;
out float vShade;
out float vFlash;
out float vDist;
out vec2 vLevel;
void main() {
    vec4 v = uView * vec4(aPos, 1.0);
    gl_Position = uProj * v;
    vDist = uFog.w > 0.5 ? 0.0 : length(v.xyz);
    vLevel = uFog.w > 0.5 ? (aPos.xz - uFog.xy) * uFog.z : vec2(0.0);
    vUv = aUv;
    vLayer = aInfo.x;
    vShade = aInfo.y;
    vFlash = aInfo.z;
}
""";

    /// <summary>Entity fragment stage: array sample, alpha cutout, red flash and linear fog.</summary>
    public const string FragmentSource = """
in vec2 vUv;
flat in float vLayer;
in float vShade;
in float vFlash;
in float vDist;
in vec2 vLevel;
uniform sampler2DArray uAtlas;
uniform vec3 uSky;
uniform float uFogStart;
uniform float uFogEnd;
uniform float uMinLight;
out vec4 outColor;
void main() {
    vec4 t = texture(uAtlas, vec3(vUv, vLayer));
    if (t.a < 0.5) discard;
    vec3 col = t.rgb * max(vShade, uMinLight);
    col = mix(col, vec3(1.0, 0.15, 0.15), clamp(vFlash, 0.0, 1.0) * 0.6);
    float f = clamp((uFogEnd - vDist - length(vLevel)) / (uFogEnd - uFogStart), 0.0, 1.0);
    outColor = vec4(mix(uSky, col, f), 1.0);
}
""";

    /// <summary>Sky vertex stage: clip-space positions with a vertical gradient parameter.</summary>
    public const string SkyVertexSource = """
layout(location = 0) in vec3 aPos;
layout(location = 1) in vec2 aUv;
uniform mat4 uView;
uniform mat4 uProj;
out vec2 vUv;
void main() {
    gl_Position = uProj * uView * vec4(aPos, 1.0);
    vUv = aUv;
}
""";

    /// <summary>Sky fragment stage: textured billboard with alpha.</summary>
    public const string SkyFragmentSource = """
in vec2 vUv;
uniform sampler2DArray uAtlas;
uniform float uLayer;
uniform float uAlpha;
out vec4 outColor;
void main() {
    vec4 t = texture(uAtlas, vec3(vUv, uLayer));
    outColor = vec4(t.rgb, t.a * uAlpha);
}
""";

    /// <summary>Gradient vertex stage: full-screen triangle pair in clip space, with the world direction seen at each corner.</summary>
    public const string GradientVertexSource = """
layout(location = 0) in vec2 aPos;
uniform mat4 uView;
uniform mat4 uProj;
out vec3 vDir;
void main() {
    gl_Position = vec4(aPos, 0.999, 1.0);
    // In a parallel view (uProj[3][3] is 1) every pixel looks the same way.
    vec3 eyeDir = uProj[3][3] > 0.5 ? vec3(0.0, 0.0, -1.0) : vec3(aPos.x / uProj[0][0], aPos.y / uProj[1][1], -1.0);
    vDir = transpose(mat3(uView)) * eyeDir;
}
""";

    /// <summary>
    /// Gradient fragment stage: exactly the sky colour at and below the horizon, because terrain fades to it, and deeper towards the zenith.
    /// The change starts slowly, so that faded hills above the horizon do not stand out.
    /// </summary>
    public const string GradientFragmentSource = """
in vec3 vDir;
uniform vec3 uSky;
out vec4 outColor;
const vec3 ZENITH = vec3(0.6, 0.72, 0.9);
void main() {
    float height = smoothstep(0.0, 1.0, normalize(vDir).y);
    outColor = vec4(uSky * mix(vec3(1.0), ZENITH, height), 1.0);
}
""";
}

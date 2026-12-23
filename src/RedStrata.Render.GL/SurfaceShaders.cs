namespace RedStrata.Render.GL;

/// <summary>
/// The GLSL around the <c>surface</c> function of a <see cref="SurfaceMaterial"/>. The fragment stage is the preamble, the text of the game and
/// the epilogue, in this order, so that the line numbers of the compiler differ from those of the game by the preamble only.
/// All names of the engine start with rs, apart from the types of the interface and the textures uTex0, uTex1 and so on.
/// The vertex layout of the land is SurfaceVertex of RedStrata.Meshing, that of meshes is the one of <see cref="StaticMesh"/>. The fragment
/// stage of a mesh is the same text with RS_MESH defined before the epilogue. RS_ALPHA_TEST is defined there for materials that are not opaque:
/// only their programs have a discard.
/// </summary>
internal static class SurfaceShaders
{
    /// <summary>Vertex stage of the surface lists of the sections.</summary>
    public const string LandVertexSource = """
layout(location = 0) in ivec3 aPos;    // 1/256 m from the lowest corner of the section
layout(location = 1) in uint aLayer;
layout(location = 2) in ivec3 aNormal; // length 127
layout(location = 3) in uint aFlags;   // bits 0-3 occlusion, bit 7 emissive
layout(location = 4) in uvec4 aExtra;  // light, tint, second layer, blend
uniform mat4 rsView;
uniform mat4 rsProj;
uniform vec3 rsOffset; // corner of the section relative to the eye
uniform vec3 rsWorld;  // corner of the section in the world, modulo 1024 m
uniform vec4 rsFog;    // see CameraMatrices.Fog
uniform vec3 rsPalette[16];
#ifndef RS_POSITION
#define RS_POSITION (vec3(aPos) / 256.0) // metres from the corner
#define RS_LOCAL p                       // the corner of a section is on a whole metre
#endif
flat out uvec3 rsCell; // layer, second layer, emissive
flat out vec3 rsTint;
out vec3 rsLocal;
out vec3 rsPosition;
out vec3 rsNormal;
out vec4 rsLight;      // sky, block, face shade with occlusion, occlusion
out vec4 rsFade;       // blend, fog distance, level fog x and z
void main() {
    vec3 p = RS_POSITION;
    vec4 v = rsView * vec4(p + rsOffset, 1.0);
    gl_Position = rsProj * v;
    float dist = rsFog.w > 0.5 ? 0.0 : length(v.xyz);
    vec2 level = rsFog.w > 0.5 ? (p.xz + rsOffset.xz - rsFog.xy) * rsFog.z : vec2(0.0);
    vec3 n = normalize(vec3(aNormal));
    rsLocal = RS_LOCAL;
    rsPosition = rsWorld + p;
    rsNormal = n;
    // The face shades of the cubes, mixed for slopes.
    float face = dot(n * n, vec3(0.8, n.y > 0.0 ? 1.0 : 0.5, 0.65));
    float occlusion = 0.45 + 0.55 * float(aFlags & 15u) / 15.0;
    rsLight = vec4(float(aExtra.x & 15u) / 15.0, float(aExtra.x >> 4) / 15.0, face * occlusion, occlusion);
    rsFade = vec4(float(aExtra.w) / 255.0, dist, level);
    rsCell = uvec3(aLayer, aExtra.z, (aFlags >> 7) & 1u);
    rsTint = rsPalette[aExtra.y & 15u];
}
""";

    /// <summary>
    /// <see cref="LandVertexSource"/> for a <see cref="GpuSurfaceMesh"/>: the positions are scaled and the origin may be anywhere, not only on a
    /// whole metre. rsOffset and rsWorld are those of the origin.
    /// </summary>
    public const string ScaledVertexSource = """
uniform float rsScale; // metres per unit of the position
#define RS_POSITION (vec3(aPos) * rsScale)
#define RS_LOCAL (mod(rsWorld, 16.0) + p) // from a multiple of 16 m, as a section, so uv of periods up to 16 m agree with land

""" + LandVertexSource;

    /// <summary>Vertex stage of <see cref="MeshRenderer"/>: a <see cref="StaticMesh"/> vertex and one instance.</summary>
    public const string MeshVertexSource = """
layout(location = 0) in vec3 aPos;     // metres
layout(location = 1) in vec3 aNormal;  // length 127
layout(location = 2) in vec2 aUv;
layout(location = 3) in vec4 aColor;
layout(location = 4) in vec3 aOffset;  // instance relative to the eye
layout(location = 5) in vec3 aWorld;   // instance in the world, modulo 1024 m
layout(location = 6) in vec3 aTurn;    // cosine and sine of the yaw, scale
layout(location = 7) in uvec4 aLook;   // tint, light
uniform mat4 rsView;
uniform mat4 rsProj;
uniform vec4 rsFog;    // see CameraMatrices.Fog
flat out uvec3 rsCell; // layer, second layer, emissive: all 0 for a mesh
out vec2 rsUv;
out vec4 rsColor;      // vertex colour times tint, vertex alpha
out vec3 rsLocal;
out vec3 rsPosition;
out vec3 rsNormal;
out vec4 rsLight;      // sky, block, face shade, occlusion
out vec4 rsFade;       // blend, fog distance, level fog x and z
// Yaw 0 keeps +Z, PI/2 turns it to +X, as for the camera.
vec3 rsTurn(vec3 q) {
    return vec3(q.x * aTurn.x + q.z * aTurn.y, q.y, q.z * aTurn.x - q.x * aTurn.y);
}
void main() {
    vec3 p = rsTurn(aPos) * aTurn.z;
    vec3 rel = p + aOffset;
    vec4 v = rsView * vec4(rel, 1.0);
    gl_Position = rsProj * v;
    float dist = rsFog.w > 0.5 ? 0.0 : length(v.xyz);
    vec2 level = rsFog.w > 0.5 ? (rel.xz - rsFog.xy) * rsFog.z : vec2(0.0);
    vec3 n = dot(aNormal, aNormal) > 0.0 ? rsTurn(normalize(aNormal)) : vec3(0.0, 1.0, 0.0);
    rsLocal = fract(aWorld) + p;
    rsPosition = aWorld + p;
    rsNormal = n;
    float face = dot(n * n, vec3(0.8, n.y > 0.0 ? 1.0 : 0.5, 0.65));
    rsLight = vec4(float(aLook.a & 15u) / 15.0, float(aLook.a >> 4) / 15.0, face, 1.0);
    rsFade = vec4(0.0, dist, level);
    rsCell = uvec3(0u);
    rsUv = aUv;
    rsColor = vec4(aColor.rgb * (vec3(aLook.rgb) / 255.0), aColor.a);
}
""";

    /// <summary>What the text of the game can use. It ends with a line break.</summary>
    public const string Preamble = """
struct SurfaceIn {
    vec3 position;  // world, metres, modulo 1024
    vec3 local;     // metres from a point on a whole metre near the surface; more exact than position
    vec3 normal;    // world, unit length
    vec2 uv;        // one unit per metre along the main axis of the normal
    vec2 uvDx;      // change of uv to the next pixel to the right, for textureGrad
    vec2 uvDy;      // and to the next one up
    uint layer;     // 65535 marks a block without a look
    uint second;    // layer to mix in
    float blend;    // part of the second layer, 0 to 1
    vec3 tint;
    vec2 light;     // sky and block light, 0 to 1
    float occlusion; // 1 is open
    bool farLand;   // drawn while a FarPass is open: leave out what would come again every 1024 m
};
struct SurfaceOut {
    vec3 color;     // before light and fog; starts as the tint
    vec3 normal;    // world; starts as the normal of the surface and changes the face shade
    float emissive; // 0 is lit by the world, 1 is shown as it is
    float alpha;    // below 0.5 the pixel is not drawn; an opaque material ignores it
};
// a - b the short way round, for positions modulo 1024 m such as s.position: each part is -512 to 512.
vec3 rsDelta(vec3 a, vec3 b) {
    vec3 d = a - b;
    return d - 1024.0 * floor(d / 1024.0 + 0.5);
}
void surface(in SurfaceIn s, inout SurfaceOut o);

""";

    /// <summary>The rest of the fragment stage: light, fog and the call of the game.</summary>
    public const string Epilogue = """

flat in uvec3 rsCell;
#ifdef RS_MESH
in vec2 rsUv;
in vec4 rsColor;
#else
flat in vec3 rsTint;
#endif
in vec3 rsLocal;
in vec3 rsPosition;
in vec3 rsNormal;
in vec4 rsLight;
in vec4 rsFade;
uniform vec3 rsSky;
uniform vec3 rsBlockColor;
uniform float rsMinLight;
uniform float rsDaylight;
uniform float rsFogStart;
uniform float rsFogEnd;
uniform bool rsFarLand;
out vec4 rsFragColor;
// The plane of the main axis of the normal, as the faces of the cubes are textured. Linear, so it maps derivatives too.
vec2 rsPlane(vec3 q, vec3 a) {
    if (a.y >= a.x && a.y >= a.z) return q.xz;
    return a.x >= a.z ? vec2(q.z, -q.y) : vec2(q.x, -q.y);
}
void main() {
    // The axis is chosen per pixel: a smooth quad may change it. The derivatives are explicit, so that the mip level
    // stays right where it does, and in branches of the game.
    vec3 a = abs(rsNormal);
    SurfaceIn s;
    s.position = rsPosition;
    s.local = rsLocal;
    s.normal = normalize(rsNormal);
#ifdef RS_MESH
    // A back face is only drawn by a two sided material. Its normal is turned to the viewer.
    if (!gl_FrontFacing) s.normal = -s.normal;
    s.uv = rsUv;
    s.uvDx = dFdx(rsUv);
    s.uvDy = dFdy(rsUv);
    s.tint = rsColor.rgb;
#else
    s.uv = rsPlane(rsLocal, a);
    s.uvDx = rsPlane(dFdx(rsLocal), a);
    s.uvDy = rsPlane(dFdy(rsLocal), a);
    s.tint = rsTint;
#endif
    s.layer = rsCell.x;
    s.second = rsCell.y;
    s.blend = rsFade.x;
    s.light = rsLight.xy;
    s.occlusion = rsLight.w;
    s.farLand = rsFarLand;
    SurfaceOut o = SurfaceOut(s.tint, s.normal, float(rsCell.z), 1.0);
#ifdef RS_MESH
    o.alpha = rsColor.a;
#endif
    surface(s, o);
#ifdef RS_ALPHA_TEST
    if (o.alpha < 0.5) discard;
#endif
    vec3 col = o.color;
    if (o.emissive < 1.0) {
        float shade = rsLight.z;
#ifdef RS_MESH
        // The shade of the vertex stage is that of the front.
        if (!gl_FrontFacing) shade = dot(s.normal * s.normal, vec3(0.8, s.normal.y > 0.0 ? 1.0 : 0.5, 0.65));
#endif
        if (o.normal != s.normal) {
            vec3 n = normalize(o.normal);
            shade = dot(n * n, vec3(0.8, n.y > 0.0 ? 1.0 : 0.5, 0.65)) * rsLight.w;
        }
        vec3 l = max(vec3(rsLight.x * rsDaylight), rsLight.y * rsBlockColor);
        l = pow(l, vec3(1.4));
        l = max(l, vec3(rsMinLight));
        vec3 lit = col * (l * shade);
        col = o.emissive > 0.0 ? mix(lit, col, o.emissive) : lit;
    }
    float f = clamp((rsFogEnd - rsFade.y - length(rsFade.zw)) / (rsFogEnd - rsFogStart), 0.0, 1.0);
#ifdef RS_BLEND
    // Premultiplied, so that blending leaves the alpha of the framebuffer at 1 and no window or target turns see-through.
    float cover = clamp(o.alpha, 0.0, 1.0);
    rsFragColor = vec4(mix(rsSky, col, f) * cover, cover);
#else
    rsFragColor = vec4(mix(rsSky, col, f), 1.0);
#endif
}
""";

    // The epilogue drops alpha below 0.5, so the cutoff of a model is mapped onto it.

    /// <summary>A cooked model without a texture: the tint, which is the vertex colour.</summary>
    public const string ModelColourSource = """
uniform float cutoff;
void surface(in SurfaceIn s, inout SurfaceOut o) {
    o.alpha = cutoff <= 0.0 || o.alpha >= cutoff ? 1.0 : 0.0;
}
""";

    /// <summary>A cooked model with a texture at the uv of the vertex.</summary>
    public const string ModelSource = """
uniform float cutoff;
void surface(in SurfaceIn s, inout SurfaceOut o) {
    // Layer 65535 marks a block without a look, as in TexturedSource. It is drawn whatever the texture says.
    if (s.layer == 65535u) {
        o.color = vec3(1.0, 0.0, 1.0) * s.tint;
        o.alpha = 1.0;
        return;
    }
    vec4 t = textureGrad(uTex0, vec3(s.uv, float(s.layer)), s.uvDx, s.uvDy);
    o.color = t.rgb * s.tint;
    o.alpha = cutoff <= 0.0 || t.a * o.alpha >= cutoff ? 1.0 : 0.0;
}
""";

    /// <summary>One texture per metre along the main axis of the normal: the look of the cubes.</summary>
    public const string TexturedSource = """
void surface(in SurfaceIn s, inout SurfaceOut o) {
    // Layer 65535 marks a block without a look (BlockLooks in RedStrata.View).
    vec3 c = s.layer == 65535u ? vec3(1.0, 0.0, 1.0) : textureGrad(uTex0, vec3(s.uv, float(s.layer)), s.uvDx, s.uvDy).rgb;
    if (s.blend > 0.0) c = mix(c, textureGrad(uTex0, vec3(s.uv, float(s.second)), s.uvDx, s.uvDy).rgb, s.blend);
    o.color = c * s.tint;
}
""";

    /// <summary>Three projections along the world axes, mixed by the normal, so slopes are not stretched.</summary>
    public const string TriplanarSource = """
uniform float tilesPerMetre;
vec3 layerColor(uint layer, vec3 p, vec3 dx, vec3 dy, vec3 w) {
    float l = float(layer);
    return w.x * textureGrad(uTex0, vec3(p.z, -p.y, l), vec2(dx.z, -dx.y), vec2(dy.z, -dy.y)).rgb
         + w.y * textureGrad(uTex0, vec3(p.x, p.z, l), dx.xz, dy.xz).rgb
         + w.z * textureGrad(uTex0, vec3(p.x, -p.y, l), vec2(dx.x, -dx.y), vec2(dy.x, -dy.y)).rgb;
}
void surface(in SurfaceIn s, inout SurfaceOut o) {
    vec3 p = s.position * tilesPerMetre;
    vec3 dx = dFdx(p);
    vec3 dy = dFdy(p);
    vec3 w = s.normal * s.normal;
    w *= w;
    w /= w.x + w.y + w.z;
    vec3 c = s.layer == 65535u ? vec3(1.0, 0.0, 1.0) : layerColor(s.layer, p, dx, dy, w);
    if (s.blend > 0.0) c = mix(c, layerColor(s.second, p, dx, dy, w), s.blend);
    o.color = c * s.tint;
}
""";
}

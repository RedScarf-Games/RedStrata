using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using RedStrata.Core.Mathematics;

namespace RedStrata.Render.GL;

/// <summary>
/// How a surface looks: GLSL of the game between the light and the fog of the engine, the same text for OpenGL 3.3 and ES 3.0.
/// </summary>
/// <remarks>
/// <para>The text defines <c>void surface(in SurfaceIn s, inout SurfaceOut o)</c>; it may declare functions and uniforms of the types float,
/// vec2, vec3, vec4, int and bool. It reads its textures, all sampler2DArray, as uTex0, uTex1 and so on in the order given. Names starting
/// with rs belong to the engine, and there is no <c>#version</c> line.</para>
/// <para><c>SurfaceIn</c>: position (world metres modulo 1024, so anything periodic in it must repeat in 1024 m; see <see cref="SetPosition"/>), local (metres from a whole
/// metre near the surface), normal, uv (one per metre along the main axis of the normal), uvDx and uvDy (for textureGrad), uint layer, uint
/// second, blend, tint, light (sky, block) and occlusion, and farLand (true when drawn while a <see cref="FarPass"/> is open). <c>SurfaceOut</c>: color (starts as the tint), normal (changes the face shade),
/// emissive (1 ignores the light) and alpha (below 0.5 the pixel is not drawn, unless the material is opaque).</para>
/// <para>The alpha test is a discard in the fragment shader. It switches off early depth writes, and on the tile based GPUs of phones much of
/// their removal of hidden pixels, for everything the program draws, even where no pixel is dropped. A material made with the public
/// constructor has it, so that alpha works as written; say <c>opaque: true</c> for one that never drops a pixel. <see cref="Textured"/>,
/// <see cref="Triplanar"/> and <see cref="Model"/> with cutoff 0 are opaque: they ignore alpha, that of mesh vertices too.</para>
/// <para>A material of <see cref="Transparent"/> blends what it draws over what is there by <c>alpha</c>, as for water, glass and ghost
/// previews.</para>
/// <para>The same material draws land, meshes (<see cref="MeshRenderer"/>) and <see cref="GpuSurfaceMesh"/> objects, which see it as land does;
/// the public constructor compiles the programs of land and meshes, so that errors of the text show there; that of surface meshes is compiled at
/// its first use. The factories compile the one program that their material is made for, and the others at first use. For a mesh: uv is the
/// uv of the vertex; tint is the vertex colour times the tint of the instance; alpha starts as the alpha of the vertex colour; light is that of
/// the instance; layer, second and blend are 0, so <see cref="Textured"/> shows layer 0 of its array; occlusion is 1; position is the instance
/// modulo 1024 m plus the turned and scaled vertex, so it may run past 0 or 1024 by the size of the mesh. Cooked models use <see cref="Model"/>,
/// which maps their alpha cutoff onto the rule of 0.5.</para>
/// <para>Uniforms keep their values through a context restore. Textures are not owned. Not thread-safe.</para>
/// </remarks>
public sealed unsafe class SurfaceMaterial : IDisposable
{
    /// <summary>Most textures of one material.</summary>
    public const int MaxTextures = 8;

    /// <summary>Longest surface source, in characters.</summary>
    public const int MaxSourceLength = 65536;

    private const int MaxNameLength = 64;
    private const int MaxUniforms = 64;
    private const double WorldPeriod = 1024;

    private sealed class Uniform(string name, uint type)
    {
        public readonly string Name = name;
        public readonly uint Type = type;
        public bool IsSet;
        public float X, Y, Z, W;
    }

    private readonly GlApi _gl;
    private readonly string _source;
    private readonly GlTextureArray?[] _textures; // A null slot takes the atlas of the renderer.
    private readonly bool _alphaTest;
    private readonly bool _model;
    private readonly bool _blend;
    // Each is built at creation or at its first use: a game that never draws a kind makes no GL calls for it.
    private ShaderProgram? _land;
    private ShaderProgram? _mesh;
    private ShaderProgram? _scaled;
    private readonly List<Uniform> _uniforms = new();
    private bool _disposed;

    /// <summary>
    /// Whether <see cref="MeshRenderer"/> draws both sides of the triangles, as for leaves and flags. On a back face the normal is turned
    /// towards the viewer. Land and <see cref="GpuSurfaceMesh"/> objects ignore it and are always one sided.
    /// </summary>
    public bool DoubleSided { get; set; }

    /// <summary>The name given at creation, used in error messages.</summary>
    public string Name { get; }

    /// <summary>Whether the material was made with <see cref="Transparent"/>.</summary>
    public bool IsTransparent => _blend;

    internal GlApi Gl => _gl;

    /// <summary>Compiles the material, with the alpha test. Requires a current GL context.</summary>
    /// <param name="gl">The context.</param>
    /// <param name="name">For error messages, at most 64 characters.</param>
    /// <param name="surfaceGlsl">The text of the game, see the remarks of the class.</param>
    /// <param name="textures">At most <see cref="MaxTextures"/> arrays, bound as uTex0 and so on.</param>
    /// <exception cref="InvalidOperationException">The text does not compile or link; the message names the material and the lines of the text.</exception>
    public SurfaceMaterial(GlApi gl, string name, string surfaceGlsl, params ReadOnlySpan<GlTextureArray> textures)
        : this(gl, name, surfaceGlsl, Checked(textures), alphaTest: true, land: true, mesh: true)
    {
    }

    /// <summary>Like <see cref="SurfaceMaterial(GlApi, string, string, ReadOnlySpan{GlTextureArray})"/>, saying whether alpha matters.</summary>
    /// <param name="gl">The context.</param>
    /// <param name="name">For error messages, at most 64 characters.</param>
    /// <param name="surfaceGlsl">The text of the game.</param>
    /// <param name="opaque">
    /// True: every pixel is drawn, alpha is ignored and the programs have no discard, which is faster, above all on phones. False is what the
    /// other constructor does.
    /// </param>
    /// <param name="textures">At most <see cref="MaxTextures"/> arrays, bound as uTex0 and so on.</param>
    public SurfaceMaterial(GlApi gl, string name, string surfaceGlsl, bool opaque, params ReadOnlySpan<GlTextureArray> textures)
        : this(gl, name, surfaceGlsl, Checked(textures), alphaTest: !opaque, land: true, mesh: true)
    {
    }

    private SurfaceMaterial(GlApi gl, string name, string surfaceGlsl, GlTextureArray?[] textures, bool alphaTest, bool land, bool mesh,
        bool model = false, bool blend = false)
    {
        ArgumentNullException.ThrowIfNull(gl);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(surfaceGlsl);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(name.Length, MaxNameLength, nameof(name));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(surfaceGlsl.Length, MaxSourceLength, nameof(surfaceGlsl));
        _gl = gl;
        Name = name;
        _textures = textures;
        _source = surfaceGlsl.TrimStart('\uFEFF').ReplaceLineEndings("\n");
        _alphaTest = alphaTest;
        _model = model;
        _blend = blend;
        try
        {
            if (land)
            {
                PrepareLand();
            }

            if (mesh)
            {
                PrepareMesh();
            }
        }
        catch
        {
            _land?.Dispose();
            _mesh?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// A see-through material: <c>o.alpha</c>, from 0 (nothing) to 1 (covers all), says how much of the pixel it takes. Light and fog are
    /// those of opaque materials. It tests the depth and does not write it, so draw it after all opaque things of its depth range.
    /// </summary>
    /// <remarks>
    /// <para>For <see cref="SurfaceRenderer"/> and <see cref="MeshRenderer"/>, which draw the meshes or instances of one <c>Draw</c> from the
    /// farthest centre to the nearest. It cannot be the material of the land of <see cref="VoxelRenderer"/>. Surfaces compile here, meshes
    /// at first use.</para>
    /// <para>Not sorted: the order between calls, which is that of the game, and the triangles inside one mesh or instance. So meshes that
    /// reach around one another, or a double sided or hollow model, may blend in the wrong order. Faces turned away are not drawn, unless
    /// <see cref="DoubleSided"/> says so for meshes. Lines and other things drawn later do not see it in the depth.</para>
    /// <para>The water of <see cref="VoxelRenderer"/> is drawn inside <see cref="VoxelRenderer.Render"/>, so before: what is drawn with this
    /// material behind that water looks as if it were in front of it.</para>
    /// <para>Far land: in a perspective view draw it inside the <see cref="FarPass"/> after the opaque far land. In a parallel view, where
    /// both ranges share the depth, open a second <see cref="FarPass"/> for it after the opaque near things.</para>
    /// </remarks>
    /// <param name="gl">The context.</param>
    /// <param name="name">For error messages, at most 64 characters.</param>
    /// <param name="surfaceGlsl">The text of the game.</param>
    /// <param name="textures">At most <see cref="MaxTextures"/> arrays, bound as uTex0 and so on.</param>
    /// <exception cref="InvalidOperationException">The text does not compile or link.</exception>
    public static SurfaceMaterial Transparent(GlApi gl, string name, string surfaceGlsl, params ReadOnlySpan<GlTextureArray> textures)
    {
        var material = new SurfaceMaterial(gl, name, surfaceGlsl, Checked(textures), alphaTest: false, land: false, mesh: false, blend: true);
        material.PrepareScaled();
        return material;
    }

    /// <summary>
    /// The default look: the layer of the surface, one repeat per metre along the main axis of the normal, mixed with the second layer and tinted.
    /// </summary>
    public static SurfaceMaterial Textured(GlApi gl, GlTextureArray atlas)
    {
        ArgumentNullException.ThrowIfNull(atlas);
        return Opaque(gl, "textured", SurfaceShaders.TexturedSource, atlas);
    }

    /// <summary><see cref="Textured"/> with the atlas that the voxel renderer has at the time of drawing.</summary>
    internal static SurfaceMaterial RendererDefault(GlApi gl) =>
        new(gl, "default", SurfaceShaders.TexturedSource, new GlTextureArray?[1], alphaTest: false, land: true, mesh: false);

    /// <summary>
    /// The layers projected along the three world axes and mixed by the normal. Set("tilesPerMetre", ...) is done already.
    /// </summary>
    /// <param name="gl">The context.</param>
    /// <param name="atlas">The layers.</param>
    /// <param name="metresPerTile">Size of one repeat, 0.125 to 1024 m. 1024 divided by it must be a whole number, or the texture would jump.</param>
    public static SurfaceMaterial Triplanar(GlApi gl, GlTextureArray atlas, double metresPerTile)
    {
        ArgumentNullException.ThrowIfNull(atlas);
        double tiles = WorldPeriod / metresPerTile;
        if (!(metresPerTile >= 0.125 && metresPerTile <= WorldPeriod && Math.Abs(tiles - Math.Round(tiles)) < 1e-6))
        {
            throw new ArgumentOutOfRangeException(nameof(metresPerTile), metresPerTile,
                "A tile is 0.125 to 1024 m and goes a whole number of times into 1024 m.");
        }

        SurfaceMaterial material = Opaque(gl, "triplanar", SurfaceShaders.TriplanarSource, atlas);
        material.Set("tilesPerMetre", 1 / metresPerTile);
        return material;
    }

    /// <summary>
    /// The look of a cooked model, one per submesh: the vertex colour times the tint of the instance, times the texture if there is one. The
    /// texture is read at the uv of the vertex; on land it shows its layer of the surface.
    /// </summary>
    /// <param name="gl">The context.</param>
    /// <param name="texture">The base colour texture, or null for a submesh without one. It is not owned.</param>
    /// <param name="alphaCutoff">
    /// 0 is opaque: the alpha of texture and vertex colour is ignored, and the programs have no alpha test. Above 0 a pixel is drawn only where
    /// texture alpha times vertex alpha is at least this value; such a material may change it with Set("cutoff", ...).
    /// </param>
    /// <param name="doubleSided">The value of <see cref="DoubleSided"/>.</param>
    public static SurfaceMaterial Model(GlApi gl, GlTextureArray? texture, double alphaCutoff = 0, bool doubleSided = false)
    {
        if (!(alphaCutoff >= 0 && double.IsFinite(alphaCutoff)))
        {
            throw new ArgumentOutOfRangeException(nameof(alphaCutoff), alphaCutoff, "A cutoff is finite and not negative.");
        }

        SurfaceMaterial material = texture is null
            ? new(gl, "model colour", SurfaceShaders.ModelColourSource, new GlTextureArray?[0],
                alphaTest: alphaCutoff > 0, land: false, mesh: true, model: true)
            : new(gl, "model", SurfaceShaders.ModelSource, new GlTextureArray?[] { texture },
                alphaTest: alphaCutoff > 0, land: false, mesh: true, model: true);
        material.Set("cutoff", alphaCutoff);
        material.DoubleSided = doubleSided;
        return material;
    }

    /// <summary>
    /// Sets a uniform of the text for all later draws. A float takes x, a vec2 x and y and so on; int and bool take x. A uniform that is
    /// declared but not used is ignored.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The text has no such name, or it is a cutoff above 0 for a <see cref="Model"/> made without one.
    /// </exception>
    public void Set(string uniform, double x, double y = 0, double z = 0, double w = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrEmpty(uniform);
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z) || !double.IsFinite(w))
        {
            throw new ArgumentOutOfRangeException(nameof(x), "Uniform values must be finite.");
        }

        if (_model && !_alphaTest && x > 0 && uniform == "cutoff")
        {
            throw new ArgumentException($"Surface material '{Name}' was made opaque: give Model its cutoff.", nameof(uniform));
        }

        foreach (Uniform u in _uniforms)
        {
            if (u.Name == uniform)
            {
                u.X = (float)x;
                u.Y = (float)y;
                u.Z = (float)z;
                u.W = (float)w;
                u.IsSet = true;
                return;
            }
        }

        if (!HasWord(_source, uniform))
        {
            throw new ArgumentException($"Surface material '{Name}' has no uniform '{uniform}'.", nameof(uniform));
        }
    }

    /// <summary>
    /// Like <see cref="Set"/> for a point of the world, in a vec3 uniform of the text. It is taken modulo 1024 m here, in full precision, as
    /// <c>s.position</c> is; <c>rsDelta(s.position, uniform)</c> in the text gives the way from that point to the pixel.
    /// </summary>
    /// <exception cref="ArgumentException">The text has no such name.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The position is not finite.</exception>
    public void SetPosition(string uniform, Double3 position) =>
        Set(uniform, Wrap(position.X), Wrap(position.Y), Wrap(position.Z));

    // A value that is not finite comes out as one, so Set refuses it.
    private static double Wrap(double v) => v - (Math.Floor(v / WorldPeriod) * WorldPeriod);

    /// <summary>Deletes the programs. The textures stay.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _land?.Dispose();
        _mesh?.Dispose();
        _scaled?.Dispose();
    }

    /// <summary>Throws if the material or one of its textures is disposed: drawing with them would give an empty picture.</summary>
    internal void ThrowIfUnusable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        foreach (GlTextureArray? texture in _textures)
        {
            ObjectDisposedException.ThrowIf(texture is { IsDisposed: true }, typeof(GlTextureArray));
        }
    }

    /// <summary>Makes the program of the section surfaces current, with textures and own uniforms, and returns it.</summary>
    internal ShaderProgram UseLand(GlTextureArray atlas)
    {
        ThrowIfUnusable();
        if (_blend)
        {
            throw new InvalidOperationException($"Surface material '{Name}' is transparent: land is opaque.");
        }

        PrepareLand();
        _land!.Use();
        Apply(_land, atlas);
        return _land;
    }

    /// <summary>Like <see cref="UseLand"/> for meshes. The material has all its textures: only the default of the voxel renderer has not.</summary>
    internal ShaderProgram UseMesh()
    {
        ThrowIfUnusable();
        PrepareMesh();
        _mesh!.Use();
        Apply(_mesh, null);
        return _mesh;
    }

    /// <summary>Like <see cref="UseMesh"/> for a <see cref="GpuSurfaceMesh"/>. The first call compiles the program.</summary>
    internal ShaderProgram UseScaled()
    {
        ThrowIfUnusable();
        PrepareScaled();
        _scaled!.Use();
        Apply(_scaled, null);
        return _scaled;
    }

    internal void PrepareScaled()
    {
        ThrowIfUnusable();
        _scaled ??= BuildAndRead(SurfaceShaders.ScaledVertexSource, "");
    }

    private void PrepareLand() => _land ??= BuildAndRead(SurfaceShaders.LandVertexSource, "");

    internal void PrepareMesh() => _mesh ??= BuildAndRead(SurfaceShaders.MeshVertexSource, "\n#define RS_MESH");

    // Every program adds its uniforms: a driver may drop one from one program only.
    private ShaderProgram BuildAndRead(string vertexSource, string define)
    {
        ShaderProgram program = Build(vertexSource, define);
        try
        {
            ReadUniforms(program);
        }
        catch
        {
            program.Dispose();
            throw;
        }

        return program;
    }

    /// <summary>Sets what one frame shares, on the current program of a material.</summary>
    internal static void SetFrame(GlApi gl, ShaderProgram program, in Camera cam, in RenderEnvironment env, in Mat4 view, in Mat4 proj)
    {
        Mat4 v = view, p = proj;
        gl.UniformMatrix4fv(program.Uniform("rsView"), 1, 0, (float*)&v);
        gl.UniformMatrix4fv(program.Uniform("rsProj"), 1, 0, (float*)&p);
        gl.Uniform3f(program.Uniform("rsSky"), env.SkyR, env.SkyG, env.SkyB);
        gl.Uniform1f(program.Uniform("rsFogStart"), env.FogStart);
        gl.Uniform1f(program.Uniform("rsFogEnd"), env.FogEnd);
        CameraMatrices.Fog(cam, env.FogFromFocus, out float fogX, out float fogZ, out float fogScale, out float fogMode);
        gl.Uniform4f(program.Uniform("rsFog"), fogX, fogZ, fogScale, fogMode);
        gl.Uniform1f(program.Uniform("rsDaylight"), env.Daylight);
        gl.Uniform3f(program.Uniform("rsBlockColor"), env.BlockR, env.BlockG, env.BlockB);
        gl.Uniform1f(program.Uniform("rsMinLight"), env.MinLight);
        gl.Uniform1i(program.Uniform("rsFarLand"), gl.InFarPass ? 1 : 0);
    }

    private void Apply(ShaderProgram program, GlTextureArray? atlas)
    {
        // Downwards, so that unit 0 is the active one afterwards.
        for (int i = _textures.Length - 1; i >= 0; i--)
        {
            (_textures[i] ?? atlas!).Bind(i);
            _gl.Uniform1i(program.Uniform(TextureName(i)), i);
        }

        foreach (Uniform u in _uniforms)
        {
            if (!u.IsSet)
            {
                continue;
            }

            int location = program.Uniform(u.Name);
            switch (u.Type)
            {
                case GlConst.Float:
                    _gl.Uniform1f(location, u.X);
                    break;
                case GlConst.FloatVec2:
                    _gl.Uniform2f(location, u.X, u.Y);
                    break;
                case GlConst.FloatVec3:
                    _gl.Uniform3f(location, u.X, u.Y, u.Z);
                    break;
                case GlConst.FloatVec4:
                    _gl.Uniform4f(location, u.X, u.Y, u.Z, u.W);
                    break;
                default:
                    _gl.Uniform1i(location, (int)u.X);
                    break;
            }
        }
    }

    private static string TextureName(int index) => index switch
    {
        0 => "uTex0",
        1 => "uTex1",
        2 => "uTex2",
        3 => "uTex3",
        4 => "uTex4",
        5 => "uTex5",
        6 => "uTex6",
        _ => "uTex7",
    };

    private static GlTextureArray?[] Checked(ReadOnlySpan<GlTextureArray> textures)
    {
        if (textures.Length > MaxTextures)
        {
            throw new ArgumentException($"A material takes at most {MaxTextures} textures.", nameof(textures));
        }

        var copy = new GlTextureArray?[textures.Length];
        for (int i = 0; i < copy.Length; i++)
        {
            copy[i] = textures[i] ?? throw new ArgumentNullException(nameof(textures));
        }

        return copy;
    }

    private static SurfaceMaterial Opaque(GlApi gl, string name, string source, GlTextureArray atlas) =>
        new(gl, name, source, new GlTextureArray?[] { atlas }, alphaTest: false, land: true, mesh: false);

    private ShaderProgram Build(string vertexSource, string define)
    {
        if (_alphaTest)
        {
            define += "\n#define RS_ALPHA_TEST";
        }

        if (_blend)
        {
            define += "\n#define RS_BLEND";
        }

        var preamble = new StringBuilder(SurfaceShaders.Preamble);
        for (int i = 0; i < _textures.Length; i++)
        {
            preamble.Append("uniform sampler2DArray ").Append(TextureName(i)).Append(";\n");
        }

        string before = preamble.ToString();
        try
        {
            return new ShaderProgram(_gl, vertexSource, before + _source + define + SurfaceShaders.Epilogue);
        }
        catch (ShaderBuildException e)
        {
            int skipped = CountLines(ShaderProgram.WithHeader(_gl.Profile, before)) - 1;
            throw new InvalidOperationException(Describe(Name, e, skipped, CountLines(_source)), e);
        }
    }

    private static int CountLines(string text) => text.AsSpan().Count('\n') + 1;

    /// <summary>The compiler log with its line numbers turned into those of the text of the game.</summary>
    /// <param name="name">Name of the material.</param>
    /// <param name="error">What the driver said.</param>
    /// <param name="skipped">Lines before the text of the game.</param>
    /// <param name="lines">Lines of the text of the game.</param>
    internal static string Describe(string name, ShaderBuildException error, int skipped, int lines)
    {
        var log = new StringBuilder();
        int first = 0;
        foreach (string entry in error.Log.ReplaceLineEndings("\n").TrimEnd('\0', '\n').Split('\n'))
        {
            if (FindLine(entry, out int start, out int length, out int number))
            {
                int own = number - skipped;
                log.Append(entry.AsSpan(0, start));
                if (own >= 1 && own <= lines)
                {
                    first = first == 0 ? own : first;
                    log.Append("line ").Append(own.ToString(CultureInfo.InvariantCulture));
                }
                else
                {
                    log.Append("outside the surface source");
                }

                log.Append(entry.AsSpan(start + length));
            }
            else
            {
                log.Append(entry);
            }

            log.Append('\n');
        }

        string where = first > 0
            ? $"at line {first.ToString(CultureInfo.InvariantCulture)} of its surface source"
            : "; the source must define void surface(in SurfaceIn s, inout SurfaceOut o)";
        return $"Surface material '{name}' does not {(error.Linking ? "link" : "compile")} {where}:\n{log}";
    }

    /// <summary>Finds "0:12" (most drivers) or "0(12)" (NVIDIA): source 0, line 12.</summary>
    private static bool FindLine(string entry, out int start, out int length, out int number)
    {
        for (int i = 0; i + 2 < entry.Length; i++)
        {
            if (entry[i] != '0' || (i > 0 && entry[i - 1] != ' ') || entry[i + 1] is not (':' or '('))
            {
                continue;
            }

            int end = i + 2;
            while (end < entry.Length && char.IsAsciiDigit(entry[end]))
            {
                end++;
            }

            if (end > i + 2 && int.TryParse(entry.AsSpan(i + 2, end - i - 2), NumberStyles.None, CultureInfo.InvariantCulture, out number))
            {
                start = i;
                length = end - i + (entry[i + 1] == '(' && end < entry.Length && entry[end] == ')' ? 1 : 0);
                return true;
            }
        }

        start = length = number = 0;
        return false;
    }

    private void ReadUniforms(ShaderProgram program)
    {
        int count = 0;
        _gl.GetProgramiv(program.Handle, GlConst.ActiveUniforms, &count);
        const int Capacity = 256;
        byte* name = stackalloc byte[Capacity];
        for (int i = 0; i < count; i++)
        {
            int length = 0, size = 0;
            uint type = 0;
            _gl.GetActiveUniform(program.Handle, (uint)i, Capacity, &length, &size, &type, name);
            if (length <= 0 || length >= Capacity)
            {
                continue;
            }

            string text = Encoding.ASCII.GetString(name, length);
            if (text.StartsWith("rs", StringComparison.Ordinal) || IsOwnTexture(text) || IsKnown(text))
            {
                continue;
            }

            bool settable = size == 1 && !text.Contains('[')
                && type is GlConst.Float or GlConst.FloatVec2 or GlConst.FloatVec3 or GlConst.FloatVec4 or GlConst.Int or GlConst.Bool;
            if (!settable)
            {
                // It would stay zero, or a sampler of another kind would share unit 0 and make every draw fail.
                throw new InvalidOperationException($"Surface material '{Name}': uniform '{text}' cannot be used. "
                    + "Uniforms are single float, vec2, vec3, vec4, int or bool; textures are uTex0 and so on.");
            }

            if (_uniforms.Count == MaxUniforms)
            {
                throw new InvalidOperationException($"Surface material '{Name}' has more than {MaxUniforms} uniforms.");
            }

            _uniforms.Add(new Uniform(text, type));
        }
    }

    private bool IsKnown(string name)
    {
        foreach (Uniform u in _uniforms)
        {
            if (u.Name == name)
            {
                return true;
            }
        }

        return false;
    }

    private bool IsOwnTexture(string name)
    {
        for (int i = 0; i < _textures.Length; i++)
        {
            if (name == TextureName(i))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasWord(string text, string word)
    {
        for (int i = text.IndexOf(word, StringComparison.Ordinal); i >= 0; i = text.IndexOf(word, i + 1, StringComparison.Ordinal))
        {
            int end = i + word.Length;
            if ((i == 0 || !IsWordChar(text[i - 1])) && (end == text.Length || !IsWordChar(text[end])))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsWordChar(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';
}

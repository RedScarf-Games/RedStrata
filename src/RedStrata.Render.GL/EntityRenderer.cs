using System;

namespace RedStrata.Render.GL;

/// <summary>
/// Draws <see cref="CuboidModel"/> instances: vertices are built on the CPU each frame into one
/// buffer and drawn with a single call in <see cref="End"/>.
/// </summary>
public sealed unsafe partial class EntityRenderer : IDisposable
{
    /// <summary>Floats per vertex: position(3), uv(2), layer, shade, flash.</summary>
    public const int FloatsPerVertex = 8;

    /// <summary>Vertices per quad (two triangles).</summary>
    public const int VerticesPerQuad = 6;

    private const int FacesPerPart = 6;

    private static readonly float[] FaceShade = { 0.6f, 0.6f, 1.0f, 0.5f, 0.8f, 0.8f };

    // Corner index = x + 2*y + 4*z (0 = min, 1 = max). Faces: +X, -X, +Y, -Y, +Z, -Z.
    // Each face lists top-left, top-right, bottom-right, bottom-left as seen from outside.
    private static readonly byte[] FaceCorners =
    {
        7, 3, 1, 5,
        2, 6, 4, 0,
        6, 7, 3, 2,
        0, 1, 5, 4,
        6, 7, 5, 4,
        3, 2, 0, 1,
    };

    private static readonly byte[] QuadOrder = { 0, 1, 2, 0, 2, 3 };
    private static readonly float[] CornerU = { 0f, 1f, 1f, 0f };
    private static readonly float[] CornerV = { 0f, 0f, 1f, 1f };

    private readonly GlApi _gl;
    private readonly int _maxQuads;
    private readonly float[] _vertices;
    private int _floatCount;
    private double _eyeX;
    private double _eyeY;
    private double _eyeZ;
    private bool _active;
    private bool _disposed;
    private GlTextureArray? _atlas;
    private Camera _camera;
    private RenderEnvironment _env;

    /// <summary>Creates the renderer and its GL resources. Requires a current GL context.</summary>
    public EntityRenderer(GlApi gl, int maxQuads = 16384)
    {
        _gl = gl ?? throw new ArgumentNullException(nameof(gl));
        if (maxQuads < 1 || maxQuads > 1_000_000)
        {
            throw new ArgumentOutOfRangeException(nameof(maxQuads));
        }

        _maxQuads = maxQuads;
        _vertices = new float[maxQuads * VerticesPerQuad * FloatsPerVertex];
        CreateGlResources();
    }

    /// <summary>Starts a frame of entity drawing using the given atlas.</summary>
    public void Begin(in Camera cam, in RenderEnvironment env, GlTextureArray atlas)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(atlas);
        _camera = cam;
        _env = env;
        _atlas = atlas;
        _eyeX = cam.Eye.X;
        _eyeY = cam.Eye.Y;
        _eyeZ = cam.Eye.Z;
        _floatCount = 0;
        _active = true;
    }

    /// <summary>Queues a model instance. Silently drops it when the quad buffer is full.</summary>
    /// <param name="model">Model to draw.</param>
    /// <param name="pose">Placement of the instance.</param>
    /// <param name="partPitch">Pitch in radians per part (X axis through the pivot); shorter spans mean zero pitch.</param>
    public void Draw(CuboidModel model, in CuboidPose pose, ReadOnlySpan<float> partPitch)
    {
        if (!_active)
        {
            throw new InvalidOperationException("Call Begin before Draw.");
        }

        ArgumentNullException.ThrowIfNull(model);
        int needed = model.PartCount * FacesPerPart * VerticesPerQuad * FloatsPerVertex;
        if (_floatCount + needed > _vertices.Length)
        {
            return;
        }

        int vertices = BuildQuads(model, pose, partPitch, _vertices.AsSpan(_floatCount), _eyeX, _eyeY, _eyeZ);
        _floatCount += vertices * FloatsPerVertex;
    }

    /// <summary>
    /// Builds the vertices of one model instance in world coordinates (no eye offset). Returns the vertex count
    /// (6 per face, 36 per part).
    /// </summary>
    internal static int BuildQuads(CuboidModel model, in CuboidPose pose, ReadOnlySpan<float> partPitch, Span<float> output)
        => BuildQuads(model, pose, partPitch, output, 0.0, 0.0, 0.0);

    /// <summary>Builds the vertices of one model instance relative to the given eye position.</summary>
    internal static int BuildQuads(CuboidModel model, in CuboidPose pose, ReadOnlySpan<float> partPitch, Span<float> output,
        double eyeX, double eyeY, double eyeZ)
    {
        ReadOnlySpan<CuboidPart> parts = model.Parts;
        int needed = parts.Length * FacesPerPart * VerticesPerQuad * FloatsPerVertex;
        if (output.Length < needed)
        {
            throw new ArgumentException("Output too small for the model.", nameof(output));
        }

        Span<float> cos = stackalloc float[CuboidModel.MaxParts];
        Span<float> sin = stackalloc float[CuboidModel.MaxParts];
        for (int i = 0; i < parts.Length; i++)
        {
            double pitch = i < partPitch.Length ? partPitch[i] : 0.0;
            cos[i] = (float)Math.Cos(pitch);
            sin[i] = (float)Math.Sin(pitch);
        }

        float yawCos = (float)Math.Cos(pose.Yaw);
        float yawSin = (float)Math.Sin(pose.Yaw);
        float unit = pose.Scale / 16f;
        float baseX = (float)(pose.X - eyeX);
        float baseY = (float)(pose.Y - eyeY);
        float baseZ = (float)(pose.Z - eyeZ);
        float light = pose.Light;

        Span<float> corner = stackalloc float[8 * 3];
        int o = 0;
        for (int p = 0; p < parts.Length; p++)
        {
            CuboidPart part = parts[p];
            for (int c = 0; c < 8; c++)
            {
                float x = part.OffsetX + ((c & 1) != 0 ? part.SizeX : 0f);
                float y = part.OffsetY + ((c & 2) != 0 ? part.SizeY : 0f);
                float z = part.OffsetZ + ((c & 4) != 0 ? part.SizeZ : 0f);

                // Apply own pitch, then each ancestor's pitch, all in model space.
                int index = p;
                while (index >= 0)
                {
                    CuboidPart q = parts[index];
                    float dy = y - q.PivotY;
                    float dz = z - q.PivotZ;
                    y = q.PivotY + dy * cos[index] - dz * sin[index];
                    z = q.PivotZ + dy * sin[index] + dz * cos[index];
                    index = q.Parent;
                }

                x *= unit;
                y *= unit;
                z *= unit;
                // Yaw about the vertical axis: yaw 0 faces +Z, PI/2 faces +X.
                corner[c * 3] = baseX + x * yawCos + z * yawSin;
                corner[c * 3 + 1] = baseY + y;
                corner[c * 3 + 2] = baseZ - x * yawSin + z * yawCos;
            }

            CuboidFaceLayers f = part.Faces;
            for (int face = 0; face < FacesPerPart; face++)
            {
                float layer = face switch
                {
                    0 => f.PosX,
                    1 => f.NegX,
                    2 => f.PosY,
                    3 => f.NegY,
                    4 => f.PosZ,
                    _ => f.NegZ,
                };
                float shade = FaceShade[face] * light;
                for (int v = 0; v < VerticesPerQuad; v++)
                {
                    int k = QuadOrder[v];
                    int ci = FaceCorners[face * 4 + k] * 3;
                    output[o] = corner[ci];
                    output[o + 1] = corner[ci + 1];
                    output[o + 2] = corner[ci + 2];
                    output[o + 3] = CornerU[k];
                    output[o + 4] = CornerV[k];
                    output[o + 5] = layer;
                    output[o + 6] = shade;
                    output[o + 7] = pose.Flash;
                    o += FloatsPerVertex;
                }
            }
        }

        return o / FloatsPerVertex;
    }
}

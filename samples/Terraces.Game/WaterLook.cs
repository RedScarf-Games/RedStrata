using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using RedStrata.App;
using RedStrata.Assets;
using RedStrata.Core.Mathematics;
using RedStrata.Meshing;
using RedStrata.Render.GL;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace Terraces;

/// <summary>
/// Draws the water as a transparent surface with a mesh for each chunk, and the springs and drains. A mesh is made again only after its water has changed, and moving
/// water never touches the meshes of the land.
/// </summary>
public sealed class WaterLook : IDisposable
{
    // The deeper the water, the less of the ground is seen through it.
    private const string Glsl = """
        uniform float time;

        void surface(in SurfaceIn s, inout SurfaceOut o) {
            float cover = 1.0 - exp(-3.2 * s.blend); // The blend is 1 where it is 2 m deep.
            vec3 c = mix(vec3(0.30, 0.58, 0.62), vec3(0.05, 0.20, 0.36), cover);
            o.alpha = 0.25 + 0.75 * cover;
            if (s.second == 1u) {
                // A fall: streaks that run down.
                float streak = sin(s.uv.x * 23.0) * sin(s.uv.x * 9.0 + s.position.y * 3.0 + time * 9.0);
                c = mix(c, vec3(0.86, 0.94, 0.97), 0.55 + 0.3 * streak);
                o.alpha = max(o.alpha, 0.65 + 0.25 * streak);
            } else {
                // Waves whose lengths fit into 1024 m, after which the position comes again.
                vec2 p = s.position.xz * (6.2831853 / 1024.0);
                c *= 1.0 + 0.05 * sin(p.x * 277.0 + time * 1.3 + sin(p.y * 180.0 - time)) * sin(p.y * 311.0 - time * 1.1);
            }
            o.color = c;
            o.normal = vec3(0.0, 1.0, 0.0); // The low sides of flowing water shall not show as lines.
        }
        """;

    private const int Side = Water.Side;

    /// <summary>Most meshes that are made in one frame. The others follow in the next ones.</summary>
    private const int MaxMeshesPerFrame = 8;

    /// <summary>Heights and places in the meshes are in 1/256 m.</summary>
    private const int Unit = SurfaceVertex.UnitsPerMetre;

    /// <summary>A side of the water that is higher is drawn as a fall.</summary>
    private const int Fall = Unit / 3;

    private const int Row = Side + 2;

    private sealed class ChunkMesh(GpuSurfaceMesh mesh)
    {
        public readonly GpuSurfaceMesh Mesh = mesh;
        public readonly List<MeshInstance> Springs = [], Drains = [];
        public int Version;
        public SlopeGround? Ground; // Only on smooth land.
    }

    private readonly Water _water;
    private readonly VoxelWorld _land;
    private readonly SurfaceRenderer _surfaces;
    private readonly SurfaceMaterial _material;
    private readonly MeshRenderer _models;
    private readonly GpuModel _spring, _drain;
    private readonly Dictionary<ChunkPos, ChunkMesh> _chunks = [];
    private readonly SurfaceMesh _building = new();
    private readonly SlopeWater? _slopes; // Null on stepped land.
    private readonly List<GpuSurfaceMesh> _drawn = [];
    private readonly List<MeshInstance> _springs = [], _drains = [];
    private int _next;

    // The columns of a chunk with one more on each side: the ground, the depth of the water, and the height of what is seen.
    private readonly int[] _ground = new int[Row * Row], _depth = new int[Row * Row], _top = new int[Row * Row];

    public WaterLook(GlApi gl, VoxelWorld land, Water water, AssetPack pack)
    {
        (_land, _water) = (land, water);
        _slopes = land.Materials.HasSmooth ? new SlopeWater() : null;
        _surfaces = new SurfaceRenderer(gl);
        _material = SurfaceMaterial.Transparent(gl, "water", Glsl);
        _surfaces.Prepare(_material);
        _models = new MeshRenderer(gl);
        _spring = new GpuModel(gl, pack.LoadMesh("models/spring.glb"), _models);
        _drain = new GpuModel(gl, pack.LoadMesh("models/drain.glb"), _models);
    }

    /// <summary>Meshes that were made since the start.</summary>
    public long MeshesMade { get; private set; }

    /// <summary>Makes the meshes of water that has changed. Call it once per frame.</summary>
    /// <param name="focus">Middle of what is shown.</param>
    /// <param name="radius">Chunks around it.</param>
    public void Update(Double3 focus, int radius)
    {
        Int3 at = focus.FloorToCell();
        ChunkPos middle = WorldLayout.ChunkOf(at.X, at.Z);
        foreach ((ChunkPos pos, ChunkMesh chunk) in _chunks)
        {
            bool near = Math.Max(Math.Abs(pos.X - middle.X), Math.Abs(pos.Z - middle.Z)) <= radius;
            if ((!near || VersionAround(pos) == 0) && _chunks.Remove(pos)) chunk.Mesh.Dispose();
        }

        // It begins where the last frame stopped, so that a flood does not keep the work at one end.
        int side = (2 * radius) + 1, made = 0;
        for (int i = 0; i < side * side; i++)
        {
            int place = (_next + i) % (side * side);
            var pos = new ChunkPos(middle.X - radius + (place % side), middle.Z - radius + (place / side));
            int version = VersionAround(pos);
            if (version == 0) continue;
            if (!_chunks.TryGetValue(pos, out ChunkMesh? chunk)) _chunks.Add(pos, chunk = new ChunkMesh(_surfaces.CreateMesh()));
            if (chunk.Version == version) continue;
            if (made++ == MaxMeshesPerFrame)
            {
                _next = place;
                return;
            }

            chunk.Version = version;
            Make(pos, chunk);
        }
    }

    /// <summary>Changes when the mesh of a chunk has to be made again; 0 when there is nothing to draw.</summary>
    private int VersionAround(ChunkPos pos)
    {
        // On smooth land the shore of a lake can lie in a chunk that has no water of its own, and corners are shared with all 8 around.
        if (_slopes is not null)
        {
            int sum = 0;
            for (int z = -1; z <= 1; z++)
            {
                for (int x = -1; x <= 1; x++) sum += _water.VersionOf(new ChunkPos(pos.X + x, pos.Z + z));
            }

            return sum;
        }

        if (_water.VersionOf(pos) == 0) return 0;

        // The sides at the edges of a chunk go down to the water in the next one.
        return _water.VersionOf(pos) + _water.VersionOf(new ChunkPos(pos.X - 1, pos.Z)) + _water.VersionOf(new ChunkPos(pos.X + 1, pos.Z))
            + _water.VersionOf(new ChunkPos(pos.X, pos.Z - 1)) + _water.VersionOf(new ChunkPos(pos.X, pos.Z + 1));
    }

    /// <summary>Draws the springs and drains. Call it before the ground is drawn.</summary>
    public void DrawSources(in Camera camera, in RenderEnvironment environment)
    {
        _springs.Clear();
        _drains.Clear();
        foreach (ChunkMesh chunk in _chunks.Values)
        {
            _springs.AddRange(chunk.Springs);
            _drains.AddRange(chunk.Drains);
        }

        _models.Begin(camera, environment);
        _spring.Draw(_models, CollectionsMarshal.AsSpan(_springs));
        _drain.Draw(_models, CollectionsMarshal.AsSpan(_drains));
    }

    /// <summary>Draws the water. Call it after the ground and all that is not transparent, because that is seen through it.</summary>
    /// <param name="camera">The viewer.</param>
    /// <param name="environment">Light and fog of the land.</param>
    /// <param name="time">Seconds, for the waves.</param>
    public void Draw(in Camera camera, in RenderEnvironment environment, double time)
    {
        _drawn.Clear();
        foreach (ChunkMesh chunk in _chunks.Values)
        {
            if (chunk.Mesh.QuadCount != 0) _drawn.Add(chunk.Mesh);
        }

        _material.Set("time", time % 3600);
        _surfaces.Begin(camera, environment);
        _surfaces.Draw(_material, CollectionsMarshal.AsSpan(_drawn));
    }

    public void Dispose()
    {
        foreach (ChunkMesh chunk in _chunks.Values) chunk.Mesh.Dispose();
        _drain.Dispose();
        _spring.Dispose();
        _models.Dispose();
        _material.Dispose();
        _surfaces.Dispose();
    }

    /// <summary>One level quad for each wet column, and its sides down to lower neighbours, as the land has them.</summary>
    private void Make(ChunkPos pos, ChunkMesh chunk)
    {
        if (_slopes is not null)
        {
            MakeSloped(_slopes, pos, chunk);
            return;
        }

        (int baseX, int baseZ) = (pos.X * Side, pos.Z * Side);
        ReadColumns(baseX, baseZ);
        _building.Clear();
        chunk.Springs.Clear();
        chunk.Drains.Clear();
        for (int z = 0; z < Side; z++)
        {
            for (int x = 0; x < Side; x++)
            {
                int i = Index(x, z);
                Source source = _water.SourceAt(baseX + x, baseZ + z);
                if (source != Source.None)
                {
                    List<MeshInstance> models = source == Source.Spring ? chunk.Springs : chunk.Drains;
                    models.Add(new MeshInstance(new Double3(baseX + x + 0.5, _ground[i] / (double)Unit, baseZ + z + 0.5)));
                }

                if (_top[i] == _ground[i]) continue;
                byte deep = (byte)Math.Min(255, (_top[i] - _ground[i]) / 2); // 2 m and more are dark.
                (int x0, int z0, int x1, int z1) = (x * Unit, z * Unit, (x + 1) * Unit, (z + 1) * Unit);
                var up = new Int3(0, 1, 0);
                _building.Quad(At(x0, _top[i], z0, up, deep), At(x0, _top[i], z1, up, deep), At(x1, _top[i], z1, up, deep), At(x1, _top[i], z0, up, deep));
                AddSide(i, Index(x - 1, z), x0, z0, x0, z1, new Int3(-1, 0, 0), deep);
                AddSide(i, Index(x + 1, z), x1, z1, x1, z0, new Int3(1, 0, 0), deep);
                AddSide(i, Index(x, z - 1), x1, z0, x0, z0, new Int3(0, 0, -1), deep);
                AddSide(i, Index(x, z + 1), x0, z1, x1, z1, new Int3(0, 0, 1), deep);
            }
        }

        chunk.Mesh.SetData(new Double3(baseX, 0, baseZ), 1, _building.Bytes);
        MeshesMade++;
    }

    /// <summary>The same for smooth land, see <see cref="SlopeWater"/>.</summary>
    private void MakeSloped(SlopeWater slopes, ChunkPos pos, ChunkMesh chunk)
    {
        (int baseX, int baseZ) = (pos.X * Side, pos.Z * Side);
        SlopeWater.Read(_land, _water, pos, _ground, _depth);
        chunk.Springs.Clear();
        chunk.Drains.Clear();
        for (int z = 0; z < Side; z++)
        {
            for (int x = 0; x < Side; x++)
            {
                Source source = _water.SourceAt(baseX + x, baseZ + z);
                if (source == Source.None) continue;

                // The middle of a column on a slope is not as high as the column.
                double height = Heights.At(_land, baseX + x + 0.5, baseZ + z + 0.5) ?? 0;
                List<MeshInstance> models = source == Source.Spring ? chunk.Springs : chunk.Drains;
                models.Add(new MeshInstance(new Double3(baseX + x + 0.5, height, baseZ + z + 0.5)));
            }
        }

        // Dry chunks far from water do not pay for the corners.
        _building.Clear();
        if (_depth.AsSpan().ContainsAnyExcept(0))
        {
            chunk.Ground ??= new SlopeGround();
            chunk.Ground.Update(_land, pos, _ground);
            slopes.Build(_ground, _depth, chunk.Ground.Corners, _building);
        }

        chunk.Mesh.SetData(new Double3(baseX, 0, baseZ), 1, _building.Bytes);
        MeshesMade++;
    }

    /// <summary>The columns of a chunk and those around it, from which <see cref="Make"/> works.</summary>
    private void ReadColumns(int baseX, int baseZ)
    {
        for (int z = -1; z <= Side; z++)
        {
            for (int x = -1; x <= Side; x++)
            {
                int i = Index(x, z);
                _ground[i] = _land.TryGetSurface(baseX + x, baseZ + z, out Fixed top, out _) ? top.Raw : 0;
                _depth[i] = _water.DepthAt(baseX + x, baseZ + z);
                _top[i] = _ground[i] + (_depth[i] < Water.Visible ? 0 : _depth[i] / (Water.Metre / Unit));
            }
        }

        // Thin water between deeper water is drawn too, or a stream would have holes.
        for (int z = 0; z < Side; z++)
        {
            for (int x = 0; x < Side; x++)
            {
                int i = Index(x, z);
                if (_depth[i] is 0 or >= Water.Visible) continue;
                int wet = 0;
                foreach (int next in (ReadOnlySpan<int>)[i - 1, i + 1, i - Row, i + Row]) wet += _depth[next] < Water.Visible ? 0 : 1;
                if (wet >= 2) _top[i] = _ground[i] + (Unit / 64);
            }
        }
    }

    /// <summary>The side of a wet column towards a lower one.</summary>
    private void AddSide(int column, int next, int x0, int z0, int x1, int z1, Int3 normal, byte deep)
    {
        int top = _top[column], bottom = _top[next];
        if (bottom >= top) return;
        bool fall = top - bottom > Fall;

        // Where the land has its own side in the same plane, it leans outwards. Elsewhere it would lie over the lower water and show as a line.
        int lean = _ground[column] > bottom ? Unit / 16 : 0;
        (int outX, int outZ) = (normal.X * lean, normal.Z * lean);
        _building.Quad(At(x0, top, z0, normal, deep, fall), At(x0 + outX, bottom, z0 + outZ, normal, deep, fall),
            At(x1 + outX, bottom, z1 + outZ, normal, deep, fall), At(x1, top, z1, normal, deep, fall));
    }

    private static SurfaceVertex At(int x, int y, int z, Int3 normal, byte deep, bool fall = false) =>
        new(x, y, z, normal.X * 127, normal.Y * 127, normal.Z * 127, layer: 0, light: 15, secondLayer: fall ? (byte)1 : (byte)0, blend: deep);

    /// <summary>Place of a column in the arrays, which begin with the row and the column before the chunk.</summary>
    private static int Index(int x, int z) => ((z + 1) * Row) + x + 1;
}

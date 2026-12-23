using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Render.GL;
using RedStrata.World;

namespace RedStrata.View;

/// <summary>
/// The natural land beyond a <see cref="WorldView"/>, up to some kilometres away, as tiles that get coarser with the distance. Workers
/// sample the generator and make the tiles; the main thread uploads them within a budget. Main thread only.
/// </summary>
/// <remarks>
/// <para>Each frame: <see cref="WorldView.Update"/>, then <see cref="Update"/>. Draw <see cref="VoxelRenderer.BeginFrame"/> and the sky,
/// then <see cref="Draw"/>, then the renderer with <c>clear: false</c>. All with the same camera and environment.</para>
/// <para><b>A parallel view</b> (<see cref="Camera.OrthoHeight"/>) draws nothing beyond <see cref="Camera.Far"/>, 512 m if unset. Set it to
/// <see cref="FarDistance"/>, which costs nothing there. A perspective view needs no such setting: the far land has a depth range of its own.</para>
/// <para>The environment has one fog for both lands. Set <see cref="RenderEnvironment.FogEnd"/> to the radius of the far land or a little
/// less, and the start to about half of it: with the fog of the near land the far land would not be seen.</para>
/// <para>Where the view shows a chunk column with all its sections, the far land has a hole, so it never sticks out of land that was dug
/// away or lies a little lower than the coarse one. Only the outermost ring of chunks, which the view drops next, has both lands. Around the hole a wall goes down to the bottom of the world. Until the near land is
/// there, at the start or after a lost context, the far land is in its place, but a perspective view draws none of it closer to the eye
/// than <see cref="FarPass.DefaultNear"/>.</para>
/// <para>It shows what the field says: land up to its surface, and fluid on top as opaque land in the look of the fluid. Caves, blocks,
/// objects and edits do not show. For edits, such as an open pit far away, give it a field that knows them, and tell it with
/// <see cref="Invalidate"/>.</para>
/// <para>Each tile keeps its vertices twice, for the graphics card and for a lost context, of which nothing else has to be told.</para>
/// </remarks>
public sealed class FarTerrain : IDisposable
{
    private readonly GlApi _gl;
    private readonly SurfaceRenderer _renderer;
    private readonly SurfaceMaterial _material;
    private readonly SurfaceMaterial? _ownMaterial;
    private readonly GlTextureArray? _ownColors;
    private readonly FarTiles _tiles;
    private readonly double _height;
    private GpuSurfaceMesh[] _meshes = [];
    private int _meshCount;
    private long _shownVersion;
    private bool _disposed;

    /// <summary>
    /// Requires a current GL context, and compiles the material for the far land: create it while the game loads. Nothing is there until
    /// the first <see cref="Update"/>.
    /// </summary>
    /// <param name="gl">The context of the renderer of the view.</param>
    /// <param name="near">
    /// The view that draws the near land. Its looks and its workers serve the far land too: a look has to depend on the content of the
    /// cell alone. May be disposed before or after this object.
    /// </param>
    /// <param name="field">
    /// The generator of the world, or a field that also knows edits. Several workers call it at the same time, so edits have to reach it in a
    /// way that is safe for them.
    /// </param>
    /// <param name="material">
    /// Look of the far land, with the layers of the view's looks; usually the material of the near surface. Null is allowed with
    /// <see cref="BlockLooks.FromColors"/>, and shows those colours. Not owned.
    /// </param>
    /// <param name="options">Null: the defaults.</param>
    /// <exception cref="ArgumentException">There is no material, but the looks have no colours either.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An option is out of its range.</exception>
    public FarTerrain(GlApi gl, WorldView near, IBaseField field, SurfaceMaterial? material = null, FarTerrainOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(gl);
        ArgumentNullException.ThrowIfNull(near);
        ArgumentNullException.ThrowIfNull(field);
        options ??= new FarTerrainOptions();
        options.Validate();
        if (material is null && near.Looks.LayerColors.IsEmpty)
        {
            throw new ArgumentException("Looks without colours need a material, such as SurfaceMaterial.Textured.", nameof(material));
        }

        _gl = gl;
        _renderer = new SurfaceRenderer(gl);
        try
        {
            if (material is null)
            {
                _ownColors = near.Looks.CreateColorTexture(gl);
                material = _ownMaterial = SurfaceMaterial.Textured(gl, _ownColors);
            }

            _renderer.Prepare(material);
        }
        catch
        {
            _ownMaterial?.Dispose();
            _ownColors?.Dispose();
            _renderer.Dispose();
            throw;
        }

        _material = material;
        WorldLayout layout = near.Columns.Voxels.Layout;
        _height = Math.Max(Math.Abs((double)layout.MinY), Math.Abs((double)layout.MaxY));
        var source = new FarSource(field, layout, near.Columns.Voxels.Materials, near.Looks.Appearance);
        _tiles = new FarTiles(() => new Tile(_renderer.CreateMesh()), near, source, near.Columns.Jobs!, options);
    }

    /// <summary>Everything in the radius is there and current.</summary>
    public bool IsComplete => _tiles.IsComplete;

    /// <summary>Tiles that are drawn, before those outside of the picture are left out.</summary>
    public int TileCount => _tiles.Shown.Count;

    /// <summary>Bytes of the vertices of all tiles, which are there twice: for the graphics card and for a lost context.</summary>
    public long MeshBytes => _tiles.MeshBytes;

    internal FarTiles Tiles => _tiles;

    /// <summary>As <see cref="VoxelRenderer.SetTintPalette"/>, for looks with a tint.</summary>
    public void SetTintPalette(ReadOnlySpan<float> rgb16) => _renderer.SetTintPalette(rgb16);

    /// <summary>
    /// Call once per frame, after the update of the view. Takes the time that the options allow, and next to none while the focus and the
    /// near land stay as they are.
    /// </summary>
    /// <param name="focus">Middle of the land, usually the same place as for the view. A position that is not finite is ignored.</param>
    public void Update(Double3 focus) => _tiles.Update(focus);

    /// <summary>
    /// The field gives another height or material for a column. Only marks the tiles that show it, so it can be called for each edit; they
    /// are sampled again in the next updates and stay as they are until then.
    /// </summary>
    public void Invalidate(int x, int z) => _tiles.Invalidate(x, z);

    /// <summary>Metres from an eye beyond which there is no far land, the value for <see cref="Camera.Far"/> of a parallel view.</summary>
    public double FarDistance(Double3 eye)
    {
        double x = eye.X - _tiles.Center.X, z = eye.Z - _tiles.Center.Z;
        return Math.Sqrt((x * x) + (z * z)) + Math.Abs(eye.Y) + _height + _tiles.Reach;
    }

    /// <summary>
    /// Draws the far land in a <see cref="FarPass"/>. A perspective view then has a cleared depth, so the far land lies behind everything
    /// that is drawn afterwards; a parallel view keeps the depth, and ends at <see cref="Camera.Far"/>. Leaves the state of
    /// <see cref="SurfaceRenderer.Draw"/>.
    /// </summary>
    public void Draw(in Camera camera, in RenderEnvironment environment)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ListMeshes();
        if (_meshCount == 0)
        {
            return;
        }

        double far = FarDistance(camera.Eye);
        if (!double.IsFinite(far))
        {
            return;
        }

        using FarPass pass = FarPass.Begin(_gl, camera, Math.Max(far, 2 * camera.Near));
        _renderer.Begin(pass.Camera, environment);
        _renderer.Draw(_material, _meshes.AsSpan(0, _meshCount));
    }

    /// <summary>Waits up to 2 seconds for running samples and deletes everything that belongs to it.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _tiles.Dispose();
        _meshes = [];
        _meshCount = 0;
        _ownMaterial?.Dispose();
        _ownColors?.Dispose();
        _renderer.Dispose();
    }

    private void ListMeshes()
    {
        if (_shownVersion == _tiles.ShownVersion)
        {
            return;
        }

        _shownVersion = _tiles.ShownVersion;
        List<FarTile> shown = _tiles.Shown;
        if (_meshes.Length < shown.Count)
        {
            _meshes = new GpuSurfaceMesh[Math.Max(shown.Count, 2 * _meshes.Length)];
        }

        Array.Clear(_meshes); // the others may be disposed
        _meshCount = shown.Count;
        for (int i = 0; i < shown.Count; i++)
        {
            _meshes[i] = ((Tile)shown[i].Mesh!).Mesh;
        }
    }

    private sealed class Tile(GpuSurfaceMesh mesh) : IFarMesh
    {
        public GpuSurfaceMesh Mesh { get; } = mesh;

        public void SetData(Double3 origin, double scale, ReadOnlySpan<byte> vertices) => Mesh.SetData(origin, scale, vertices);

        public void Dispose() => Mesh.Dispose();
    }
}

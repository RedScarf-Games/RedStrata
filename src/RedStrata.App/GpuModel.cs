using System;
using RedStrata.Assets;
using RedStrata.Core.Mathematics;
using RedStrata.Render.GL;

namespace RedStrata.App;

/// <summary>
/// A cooked <see cref="MeshAsset"/> on the graphics card: the mesh, its base colour texture and a
/// <see cref="SurfaceMaterial.Model"/> for each submesh. Submeshes with the same settings share one material.
/// Owns its GL objects; not thread-safe. They are rebuilt with the context, without help from the game.
/// </summary>
/// <remarks>The asset is not needed after construction. <see cref="MeshAsset.Solids"/> are not used: the game keeps them.</remarks>
public sealed class GpuModel : IDisposable
{
    private readonly StaticMesh _mesh;
    private readonly GlTextureArray? _texture;
    private readonly MeshSubmesh[] _submeshes;
    private readonly SurfaceMaterial[] _materials; // One for each submesh; equal ones are the same object.
    private bool _disposed;

    /// <summary>Uploads the model. Requires a current GL context. If it fails, nothing of it stays on the graphics card.</summary>
    /// <param name="gl">The context.</param>
    /// <param name="asset">The model.</param>
    /// <param name="prepare">The renderer that will draw the model, to compile now what it needs, while loading.</param>
    public GpuModel(GlApi gl, MeshAsset asset, MeshRenderer? prepare = null)
    {
        ArgumentNullException.ThrowIfNull(gl);
        ArgumentNullException.ThrowIfNull(asset);
        _submeshes = asset.Submeshes.ToArray();
        _materials = new SurfaceMaterial[_submeshes.Length];
        _mesh = new StaticMesh(gl, asset.VertexData, asset.Indices, asset.Bounds);
        try
        {
            if (asset.BaseColorTexture is { } t)
            {
                _texture = GlTextureArray.Create(gl, t.Width, t.Height, t.Layers, t.MipCount, t.Pixels);
            }

            for (int i = 0; i < _submeshes.Length; i++)
            {
                _materials[i] = Shared(i) ?? CreateMaterial(gl, _submeshes[i]);
                prepare?.Prepare(_materials[i]);
            }
        }
        catch
        {
            Release();
            throw;
        }
    }

    /// <summary>Number of submeshes, in the order of <see cref="MeshAsset.Submeshes"/>.</summary>
    public int SubmeshCount => _submeshes.Length;

    /// <summary>Box around all vertices, in metres from the origin of the model.</summary>
    public Aabb Bounds => _mesh.Bounds;

    /// <summary>The base colour texture, or null. For a material of the game; the model owns it.</summary>
    public GlTextureArray? Texture => _texture;

    /// <summary>
    /// The material of a submesh; the model owns it. Submeshes with the same texture use, alpha cutoff and sides have
    /// the same object, so a change to it shows on all of them.
    /// </summary>
    public SurfaceMaterial Material(int submesh)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(submesh);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(submesh, _materials.Length);
        return _materials[submesh];
    }

    /// <summary>The material of the first submesh with this material name in the source file, see <see cref="Material(int)"/>.</summary>
    /// <exception cref="ArgumentException">No submesh has the name.</exception>
    public SurfaceMaterial Material(string name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);
        for (int i = 0; i < _submeshes.Length; i++)
        {
            if (string.Equals(_submeshes[i].Material, name, StringComparison.Ordinal))
            {
                return _materials[i];
            }
        }

        throw new ArgumentException($"The model has no material '{name}'.", nameof(name));
    }

    /// <summary>Draws the instances with all submeshes, between <see cref="MeshRenderer.Begin"/> and the next frame.</summary>
    /// <returns>Number of instances drawn: those in view.</returns>
    public int Draw(MeshRenderer renderer, ReadOnlySpan<MeshInstance> instances)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        ObjectDisposedException.ThrowIf(_disposed, this);
        int drawn = 0;
        for (int i = 0; i < _submeshes.Length; i++)
        {
            // Instances are dropped by the bounds of the whole mesh, so every submesh draws the same ones.
            drawn = renderer.Draw(_mesh, _materials[i], instances, _submeshes[i].FirstIndex, _submeshes[i].IndexCount);
        }

        return drawn;
    }

    /// <summary>
    /// Draws the whole model with one material of the game, such as a ghost of a building. Its
    /// <see cref="SurfaceMaterial.DoubleSided"/> counts, not that of the submeshes, and it cuts holes only if its own code does.
    /// </summary>
    /// <returns>Number of instances drawn: those in view.</returns>
    public int Draw(MeshRenderer renderer, SurfaceMaterial material, ReadOnlySpan<MeshInstance> instances)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        ObjectDisposedException.ThrowIf(_disposed, this);
        return renderer.Draw(_mesh, material, instances);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Release();
    }

    /// <summary>The material of an earlier submesh with the same settings.</summary>
    private SurfaceMaterial? Shared(int submesh)
    {
        MeshSubmesh part = _submeshes[submesh];
        for (int i = 0; i < submesh; i++)
        {
            MeshSubmesh other = _submeshes[i];
            if (other.Textured == part.Textured && other.AlphaCutoff == part.AlphaCutoff && other.DoubleSided == part.DoubleSided)
            {
                return _materials[i];
            }
        }

        return null;
    }

    private SurfaceMaterial CreateMaterial(GlApi gl, in MeshSubmesh part) =>
        SurfaceMaterial.Model(gl, part.Textured ? _texture : null, part.AlphaCutoff, part.DoubleSided);

    // Also after a constructor that failed halfway: the rest of the array is null then. A material may be disposed twice.
    private void Release()
    {
        foreach (SurfaceMaterial? material in _materials)
        {
            material?.Dispose();
        }

        _texture?.Dispose();
        _mesh.Dispose();
    }
}

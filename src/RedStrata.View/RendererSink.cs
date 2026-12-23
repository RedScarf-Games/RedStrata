using System;
using RedStrata.Meshing;
using RedStrata.Render.GL;

namespace RedStrata.View;

/// <summary>Puts meshes into a <see cref="VoxelRenderer"/> and owns the texture array of <see cref="BlockLooks.FromColors"/>.</summary>
internal sealed class RendererSink : ISectionSink
{
    private readonly VoxelRenderer _renderer;
    private readonly GlTextureArray? _colors;

    public RendererSink(VoxelRenderer renderer, BlockLooks looks)
    {
        _renderer = renderer;
        _colors = looks.LayerColors.IsEmpty ? null : looks.CreateColorTexture(renderer.Gl); // otherwise the game sets its own
        if (_colors is not null)
        {
            renderer.SetTextures(_colors);
        }
    }

    public int ResetCount => _renderer.ResetCount;

    public void Set(SectionPos section, MeshBuffer mesh) => _renderer.SetSection(
        section.Cx, section.Sy, section.Cz, mesh.Opaque, mesh.OpaqueVertexCount, mesh.Translucent, mesh.TranslucentVertexCount,
        mesh.Surface.Bytes, mesh.Surface.VertexCount);

    public void Remove(SectionPos section) => _renderer.RemoveSection(section.Cx, section.Sy, section.Cz);

    public void Dispose()
    {
        _renderer.Clear();
        if (_colors is not null)
        {
            _renderer.SetTextures(null);
            _colors.Dispose();
        }
    }
}

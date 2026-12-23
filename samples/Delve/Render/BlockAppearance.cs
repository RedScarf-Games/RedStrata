using System;
using System.Diagnostics;
using Delve.Assets;
using Delve.Game;
using RedStrata.Meshing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace Delve.Render;

/// <summary>Maps block kinds, items and UI names to atlas layers and mesher appearances.</summary>
internal sealed class BlockAppearance
{
    private readonly DelveContent _content;
    private readonly DelveMaterials _materials;
    private readonly VoxelAppearance[] _table;
    private readonly ushort[] _blockSide;
    private readonly ushort[] _crack = new ushort[10];

    /// <summary>Builds the per-kind tables.</summary>
    public BlockAppearance(DelveContent content, DelveMaterials materials)
    {
        _content = content ?? throw new ArgumentNullException(nameof(content));
        _materials = materials ?? throw new ArgumentNullException(nameof(materials));
        int count = (int)BlockKind.Count;
        _table = new VoxelAppearance[count];
        _blockSide = new ushort[count];
        for (int i = 0; i < count; i++)
        {
            var kind = (BlockKind)i;
            BlockDef def = content.Block(kind);
            ushort top = Layer(def.Textures.Top);
            ushort side = Layer(def.Textures.Side);
            ushort bottom = Layer(def.Textures.Bottom);
            _blockSide[i] = side;
            VoxelRenderMode mode = def.Shape switch
            {
                BlockShape.Cube => VoxelRenderMode.Opaque,
                BlockShape.Cutout => VoxelRenderMode.Cutout,
                BlockShape.Cross => VoxelRenderMode.Cross,
                BlockShape.Fluid => VoxelRenderMode.Translucent,
                _ => VoxelRenderMode.Invisible,
            };
            bool emissive = def.LightEmission >= 10 || kind is BlockKind.EmberHeart
                or BlockKind.Lava or BlockKind.GlowMushroom or BlockKind.Torch;
            _table[i] = mode == VoxelRenderMode.Invisible || kind == BlockKind.Air
                ? VoxelAppearance.Invisible
                : new VoxelAppearance(mode, top, side, bottom, emissive);
        }
        for (int i = 0; i < _crack.Length; i++)
        {
            _crack[i] = Layer("fx/crack_" + i);
        }
    }

    /// <summary>Mesher callback: effective material, or the fluid when the material is air.</summary>
    public VoxelAppearance Resolve(in CellInfo cell)
    {
        MaterialId m = cell.Material.IsAir ? cell.Fluid : cell.Material;
        if (m.IsAir) return VoxelAppearance.Invisible;
        return _table[(int)_materials.KindOf(m)];
    }

    /// <summary>Atlas layer for an item icon; block items use their block's side texture.</summary>
    public ushort ItemIcon(ItemId id)
    {
        if (!_content.HasItem(id)) return 0;
        ItemDef def = _content.Item(id);
        if (def.Places != BlockKind.Air) return _blockSide[(int)def.Places];
        return Layer(def.Icon);
    }

    /// <summary>Layer for a break-crack overlay stage (clamped to 0..9).</summary>
    public ushort CrackLayer(int stage0to9) => _crack[Math.Clamp(stage0to9, 0, 9)];

    /// <summary>Layer for a UI sprite, e.g. "heart_full" (the "ui/" prefix is added when missing).</summary>
    public ushort UiLayer(string name) => Layer(name.Contains('/') ? name : "ui/" + name);

    private static ushort Layer(string name)
    {
        int index = DelveAtlas.IndexOf(name);
        if (index < 0)
        {
            Debug.WriteLine("Delve atlas: missing texture '" + name + "'");
            return 0;
        }
        return (ushort)index;
    }
}

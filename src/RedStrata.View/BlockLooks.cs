using System;
using System.Collections.Generic;
using RedStrata.Lighting;
using RedStrata.Meshing;
using RedStrata.Render.GL;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.View;

/// <summary>How the materials of a world are drawn and lit. Immutable; any thread may read it.</summary>
public sealed class BlockLooks
{
    /// <summary>Most different colours for <see cref="FromColors"/>. OpenGL 3.3 guarantees this many texture layers.</summary>
    internal const int MaxColors = 256;

    /// <summary>
    /// Texture layer of <see cref="Placeholder"/>. It is behind every texture array, and OpenGL then takes the last layer, which is
    /// magenta in the array of <see cref="FromColors"/>.
    /// </summary>
    internal const ushort PlaceholderLayer = ushort.MaxValue;

    internal const int PlaceholderColor = 0xFF00FF;

    /// <summary>Look of content that the game no longer has: a cube that glows, so that it has the same colour everywhere.</summary>
    internal static readonly VoxelAppearance Placeholder =
        new(VoxelRenderMode.Opaque, PlaceholderLayer, PlaceholderLayer, PlaceholderLayer, Emissive: true);

    private readonly int[]? _layerColors;

    /// <summary>
    /// Full control over texture layers, modes and tint. The delegates must be pure and thread-safe. Set the textures with
    /// <see cref="VoxelRenderer.SetTextures"/>.
    /// </summary>
    /// <param name="appearance">Look of a cell.</param>
    /// <param name="light">
    /// Emission and opacity of a cell; null means that the view does not turn on light. A cell for which it throws counts as clear.
    /// Workers call it too, so it must give the same answer for the same cell every time and read no game state that can change.
    /// </param>
    public BlockLooks(AppearanceResolver appearance, LightPropsResolver? light = null)
    {
        ArgumentNullException.ThrowIfNull(appearance);
        Appearance = appearance;
        Light = light;
    }

    private BlockLooks(AppearanceResolver appearance, LightPropsResolver? light, int[]? layerColors)
        : this(appearance, light)
    {
        _layerColors = layerColors;
    }

    internal AppearanceResolver Appearance { get; }

    internal LightPropsResolver? Light { get; }

    /// <summary>Colours (0xRRGGBB) of the texture layers the view has to make; empty if the game sets its own textures.</summary>
    internal ReadOnlySpan<int> LayerColors => _layerColors;

    /// <summary>
    /// One colour (0xRRGGBB) per material id; the entry of air is ignored. Layered materials are land with the mode
    /// <see cref="VoxelRenderMode.Surface"/>, and opaque ones are full cubes; both block light. Fluids are drawn in the translucent
    /// pass, and every other material is a cube that hides nothing and lets light through.
    /// Register all materials first: one added later is invisible.
    /// </summary>
    /// <exception cref="ArgumentException">There is not one colour per material, or more than 256 differ.</exception>
    public static BlockLooks FromColors(MaterialRegistry materials, ReadOnlySpan<int> colors)
    {
        ArgumentNullException.ThrowIfNull(materials);
        int count = materials.MaterialCount;
        if (colors.Length != count)
        {
            throw new ArgumentException($"Expected one colour for each of the {count} material ids (air included), got {colors.Length}.", nameof(colors));
        }

        var layers = new Dictionary<int, ushort>();
        var layerColors = new List<int>();
        var table = new ColorTable(count);
        for (int i = 1; i < count; i++)
        {
            int color = colors[i] & 0xFFFFFF;
            if (!layers.TryGetValue(color, out ushort layer))
            {
                if (layerColors.Count == MaxColors)
                {
                    throw new ArgumentException($"More than {MaxColors} different colours. Use a texture array and the BlockLooks constructor.", nameof(colors));
                }

                layer = (ushort)layerColors.Count;
                layers.Add(color, layer);
                layerColors.Add(color);
            }

            var id = new MaterialId((ushort)i);
            VoxelRenderMode mode = materials.IsLayered(id) ? VoxelRenderMode.Surface
                : materials.IsOpaque(id) ? VoxelRenderMode.Opaque
                : materials.IsFluid(id) ? VoxelRenderMode.Translucent
                : VoxelRenderMode.Cutout;
            table.Set(i, new VoxelAppearance(mode, layer, layer, layer));
        }

        return new BlockLooks(table.Appearance, table.Light, layerColors.ToArray());
    }

    /// <summary>
    /// The colours of <see cref="FromColors"/> as a texture for a <see cref="SurfaceMaterial"/> with GLSL of the game: 1 x 1 texels, one layer
    /// for each layer of the vertices. The view makes one of its own for the land that it draws without such a material.
    /// </summary>
    /// <remarks>
    /// Read it with <c>texture(uTex0, vec3(0.5, 0.5, float(s.layer)))</c>. Content that the game no longer has comes with the layer 65535, for
    /// which <c>texture</c> takes the last one, and that is magenta; <c>texelFetch</c> gives anything.
    /// </remarks>
    /// <returns>The caller disposes it, after the materials that use it.</returns>
    /// <exception cref="InvalidOperationException">The looks are not from <see cref="FromColors"/>, or have no colour.</exception>
    public GlTextureArray CreateColorTexture(GlApi gl)
    {
        ArgumentNullException.ThrowIfNull(gl);
        ReadOnlySpan<int> colors = LayerColors;
        if (colors.IsEmpty)
        {
            throw new InvalidOperationException("Only looks from BlockLooks.FromColors have colours.");
        }

        // The colour of placeholders comes last, if the graphics card has a layer left for it.
        byte[] rgba = new byte[Math.Min(colors.Length + 1, Math.Max(gl.MaxTextureLayers, colors.Length)) * 4];
        for (int i = 0; i < rgba.Length; i += 4)
        {
            int color = i / 4 < colors.Length ? colors[i / 4] : PlaceholderColor;
            (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = ((byte)(color >> 16), (byte)(color >> 8), (byte)color, byte.MaxValue);
        }

        return GlTextureArray.Create(gl, 1, 1, rgba.Length / 4, 1, rgba);
    }

    /// <summary>
    /// The same looks for a world that may hold placeholders for removed content. The delegates are not asked about those: they
    /// get only ids that the game has registered.
    /// </summary>
    internal BlockLooks WithPlaceholders(MaterialRegistry materials)
    {
        if (!materials.HasMissing)
        {
            return this;
        }

        AppearanceResolver appearance = Appearance;
        LightPropsResolver? light = Light;
        return new BlockLooks(
            (in CellInfo cell) => IsPlaceholder(materials, in cell) ? Placeholder : appearance(in cell),
            light is null ? null : (in CellInfo cell) => IsPlaceholder(materials, in cell) ? new LightProps(0, 15) : light(in cell),
            _layerColors);
    }

    private static bool IsPlaceholder(MaterialRegistry materials, in CellInfo cell) =>
        materials.IsMissing(cell.Material) || materials.IsMissing(cell.Block) || materials.IsMissing(cell.Fluid);

    /// <summary>Appearance by material id. Filled before anyone else sees it.</summary>
    private sealed class ColorTable(int count)
    {
        private readonly VoxelAppearance[] _table = new VoxelAppearance[count];

        public void Set(int id, VoxelAppearance look) => _table[id] = look;

        public VoxelAppearance Appearance(in CellInfo cell)
        {
            int id = (cell.Material.IsAir ? cell.Fluid : cell.Material).Value;
            return (uint)id < (uint)_table.Length ? _table[id] : VoxelAppearance.Invisible;
        }

        public LightProps Light(in CellInfo cell)
        {
            int id = cell.Material.Value;
            bool blocks = (uint)id < (uint)_table.Length && _table[id].Mode is VoxelRenderMode.Opaque or VoxelRenderMode.Surface;
            return new LightProps(0, blocks ? (byte)15 : (byte)0);
        }
    }
}

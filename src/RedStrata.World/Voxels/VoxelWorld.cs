using System;
using System.Collections.Generic;
using RedStrata.Core.Collections;
using RedStrata.Core.Jobs;
using RedStrata.Core.Mathematics;

namespace RedStrata.World.Voxels;

/// <summary>
/// The layered voxel world: objects, then blocks, then the terrain overlay, then the base field.
/// Thread safety: one sim thread owns every <see cref="IVoxelWriter"/> call and every
/// <see cref="IVoxelQuery"/> call. Other threads must read <see cref="ChunkSnapshot"/>s captured by
/// <see cref="CaptureSnapshots"/> and must never touch the live world.
/// Column edits decode and re-encode the whole column, so they are O(layout height); this is an
/// edit path, not a per-tick hot path.
/// </summary>
public sealed partial class VoxelWorld : IVoxelQuery, IVoxelWriter
{
    private readonly WorldLayout _layout;
    private readonly MaterialRegistry _materials;
    private readonly IBaseField _field;
    private readonly ColumnCache _cache = new();
    private readonly LongMap<ChunkData> _chunks = new();
    private readonly ChangeJournal _journal = new();
    private ulong _stamp;

    // Instance-owned scratch for edit paths (single writer thread). Created with the first edit.
    private ColumnScratch? _scratch;
    private ColumnScratch? _before;
    private ColumnScratch? _generated;
    private TerrainSpan[] _scratchRuns = Array.Empty<TerrainSpan>();
    private readonly TerrainSpan[] _singleSpan = new TerrainSpan[1];
    private long[] _keyScratch = Array.Empty<long>();

    /// <summary>Creates an empty world over the given base field.</summary>
    public VoxelWorld(WorldLayout layout, MaterialRegistry materials, IBaseField field)
    {
        _layout = layout;
        _materials = materials ?? throw new ArgumentNullException(nameof(materials));
        _field = field ?? throw new ArgumentNullException(nameof(field));
    }

    /// <summary>The terrain cache, or null until <see cref="EnableTerrainCache"/> is called.</summary>
    public TerrainCache? Terrain { get; private set; }

    /// <summary>
    /// Creates the terrain cache that materialises generated terrain per column on <paramref name="jobs"/> workers.
    /// Columns must be requested through <see cref="Terrain"/>; unready columns fall back to the generator.
    /// </summary>
    public TerrainCache EnableTerrainCache(JobScheduler jobs, int maxColumns = 2048)
    {
        if (Terrain != null)
        {
            throw new InvalidOperationException("Terrain cache is already enabled.");
        }

        Terrain = new TerrainCache(_field, _layout, jobs, maxColumns, _materials);
        return Terrain;
    }

    /// <summary>
    /// The land as the generator makes it, without any edit, for example for the view into the distance. Any thread may ask it.
    /// </summary>
    public IBaseField Field => _field;

    /// <summary>Vertical layout of this world.</summary>
    public WorldLayout Layout => _layout;

    /// <summary>
    /// Invoked after a cell's terrain, fluid or block changes through <see cref="SetSpan(Int3, MaterialId, MaterialId, byte)"/> or <see cref="SetBlock"/>
    /// (and therefore <see cref="Excavate"/> and <see cref="Fill"/>), and after <see cref="AddObject"/> and
    /// <see cref="RemoveObject"/> returned true. Land put on a partly filled cell makes that cell full, so the cell below follows
    /// in a second call. Not invoked for no-op writes. Multiple subscribers are allowed;
    /// handlers must not edit this world re-entrantly. Whole columns raise <see cref="ColumnEdited"/> instead.
    /// </summary>
    public event Action<Int3>? CellEdited;

    /// <summary>
    /// Invoked after <see cref="SetColumn"/>, <see cref="SetSurface"/> or <see cref="RevertColumn"/> changed cells, once for each call: the lowest changed
    /// cell and the number of cells up to the highest changed one. Cells between them may be unchanged. The rules of
    /// <see cref="CellEdited"/> apply.
    /// </summary>
    public event Action<Int3, int>? ColumnEdited;

    /// <summary>
    /// Called before <see cref="SetColumn"/>, <see cref="SetSurface"/>, <see cref="RevertColumn"/>, <see cref="AddObject"/> and
    /// <see cref="RemoveObject"/> change anything. Unlike single cells (<see cref="CellWritten"/>), an owner cannot keep these for
    /// a region that is not loaded; it throws here instead: load the region first. Gets the region and the name of the call.
    /// Null, as in a world without a host, allows every write.
    /// </summary>
    internal Action<RegionPos, string>? CheckRegionEdit { get; set; }

    /// <summary>
    /// Called after every <see cref="SetSpan(Int3, MaterialId, MaterialId, byte)"/>, <see cref="SetBlock"/>, <see cref="Fill"/> and <see cref="Excavate"/>, also one
    /// that changed nothing, with the layers whose content the call decides: terrain and fluid, blocks, or both. The flag is
    /// true for <see cref="Excavate"/>, which also removes placeholders. For an owner that must repeat the call on content it has
    /// not loaded yet.
    /// </summary>
    internal Action<Int3, ChunkLayers, bool>? CellWritten { get; set; }

    /// <summary>Material registry used to resolve materials and block states.</summary>
    public MaterialRegistry Materials => _materials;

    /// <summary>The most recently issued change stamp (0 before any mutation).</summary>
    public ulong CurrentStamp => _stamp;

    /// <summary>Number of chunks that have been materialised in memory.</summary>
    public int ChunkCount => _chunks.Count;

    /// <inheritdoc />
    public CellInfo Cell(Int3 cell)
    {
        if (!_layout.ContainsY(cell.Y))
        {
            return default;
        }

        // ColumnCells.ReadSection resolves the same layers in bulk; keep the two in step.
        ChunkData? chunk = TryGetChunk(WorldLayout.ChunkOf(cell));
        TerrainAt(cell, chunk, out MaterialId material, out MaterialId fluid);
        BlockSection? blocks = chunk?.Sections[_layout.SectionIndex(cell.Y)];
        BlockStateId block = blocks == null ? default : blocks.Get(BlockIndex(cell));
        int objectId = chunk?.Objects == null ? 0 : chunk.Objects.Get(cell.X, cell.Y, cell.Z);
        if (!block.IsNone)
        {
            material = _materials.BlockMaterial(block);
        }

        if (_materials.HasLayered && block.IsNone && _materials.IsLayered(material)) return PartCell(cell, material, fluid, objectId);
        return new CellInfo(material, block, fluid, objectId);
    }

    /// <inheritdoc />
    public MaterialId TerrainMaterial(Int3 cell)
    {
        if (!_layout.ContainsY(cell.Y))
        {
            return MaterialId.Air;
        }

        TerrainAt(cell, out MaterialId material, out _);
        return material;
    }

    /// <inheritdoc />
    public bool IsMissing(Int3 cell)
    {
        if (!_materials.HasMissing || !_layout.ContainsY(cell.Y)) return false;
        TerrainAt(cell, out MaterialId material, out MaterialId fluid);
        return _materials.IsMissing(material) || _materials.IsMissing(fluid) || _materials.IsMissing(BlockAt(cell));
    }

    /// <summary>
    /// Copies the chunk column (<paramref name="cx"/>, <paramref name="cz"/>) into <paramref name="into"/> for another
    /// thread to read; every captured cell equals <see cref="Cell"/>. Owner thread only. Returns false, leaving
    /// <paramref name="into"/> cleared, when the terrain cache is off or the terrain column is not ready.
    /// </summary>
    internal bool TryCaptureColumn(int cx, int cz, ColumnCells into)
    {
        ArgumentNullException.ThrowIfNull(into);
        if (Terrain == null || !Terrain.TryGetColumn(cx, cz, out TerrainColumn? terrain))
        {
            into.Clear();
            return false;
        }

        into.Begin(terrain!, cx, cz);
        ChunkData? chunk = TryGetChunk(new ChunkPos(cx, cz));
        if (chunk == null)
        {
            return true;
        }

        if (chunk.Overlay != null)
        {
            into.CopyOverlay(chunk.Overlay, _materials);
        }

        into.CopyBlocks(chunk.Sections, _materials);
        if (chunk.Objects?.ChunkEntries(cx, cz) is { } objects)
        {
            into.CopyObjects(objects);
        }

        return true;
    }

    /// <inheritdoc />
    public bool Solid(Int3 cell)
    {
        CellInfo info = Cell(cell);
        return info.ObjectId != 0 || _materials.IsSolid(info.Material);
    }

    /// <inheritdoc />
    public RaycastHit Raycast(Double3 origin, Double3 direction, double maxDistance, MaterialFlags mask)
    {
        if (!(maxDistance >= 0) || double.IsInfinity(maxDistance))
        {
            throw new ArgumentOutOfRangeException(nameof(maxDistance), "Max distance must be finite and non-negative.");
        }

        double len = direction.Length;
        if (!(len > 0) || !double.IsFinite(len))
        {
            return RaycastHit.Miss;
        }

        double dx = direction.X / len;
        double dy = direction.Y / len;
        double dz = direction.Z / len;
        var unit = new Double3(dx, dy, dz);

        Int3 start = origin.FloorToCell();
        int stepX = dx > 0 ? 1 : dx < 0 ? -1 : 0;
        int stepY = dy > 0 ? 1 : dy < 0 ? -1 : 0;
        int stepZ = dz > 0 ? 1 : dz < 0 ? -1 : 0;
        double tDeltaX = stepX == 0 ? double.PositiveInfinity : Math.Abs(1.0 / dx);
        double tDeltaY = stepY == 0 ? double.PositiveInfinity : Math.Abs(1.0 / dy);
        double tDeltaZ = stepZ == 0 ? double.PositiveInfinity : Math.Abs(1.0 / dz);
        double tMaxX = stepX > 0 ? (start.X + 1 - origin.X) * tDeltaX
            : stepX < 0 ? (origin.X - start.X) * tDeltaX : double.PositiveInfinity;
        double tMaxY = stepY > 0 ? (start.Y + 1 - origin.Y) * tDeltaY
            : stepY < 0 ? (origin.Y - start.Y) * tDeltaY : double.PositiveInfinity;
        double tMaxZ = stepZ > 0 ? (start.Z + 1 - origin.Z) * tDeltaZ
            : stepZ < 0 ? (origin.Z - start.Z) * tDeltaZ : double.PositiveInfinity;

        bool smooth = _materials.HasSmooth;
        RaycastHit hit;
        double leaves = Math.Min(tMaxX, Math.Min(tMaxY, tMaxZ));
        if (smooth
            ? HitsSmooth(Cell(start), start, mask, in origin, in unit, 0, leaves, maxDistance, default, out hit)
            : Hits(Cell(start), start, mask, in origin, in unit, 0, leaves, maxDistance, default, out hit))
        {
            return hit;
        }

        int x = start.X;
        int y = start.Y;
        int z = start.Z;
        while (true)
        {
            double t;
            Int3 normal;
            if (tMaxX <= tMaxY && tMaxX <= tMaxZ)
            {
                t = tMaxX;
                if (t > maxDistance)
                {
                    return RaycastHit.Miss;
                }

                x += stepX;
                tMaxX += tDeltaX;
                normal = new Int3(-stepX, 0, 0);
            }
            else if (tMaxY <= tMaxZ)
            {
                t = tMaxY;
                if (t > maxDistance)
                {
                    return RaycastHit.Miss;
                }

                y += stepY;
                tMaxY += tDeltaY;
                normal = new Int3(0, -stepY, 0);
            }
            else
            {
                t = tMaxZ;
                if (t > maxDistance)
                {
                    return RaycastHit.Miss;
                }

                z += stepZ;
                tMaxZ += tDeltaZ;
                normal = new Int3(0, 0, -stepZ);
            }

            var cell = new Int3(x, y, z);
            CellInfo info = Cell(cell);
            if (smooth)
            {
                if (HitsSmooth(in info, cell, mask, in origin, in unit, t, Math.Min(tMaxX, Math.Min(tMaxY, tMaxZ)), maxDistance, normal, out hit)) return hit;
                continue;
            }

            if (info.Material.IsAir && info.Fluid.IsAir && info.ObjectId == 0) continue;
            if (Hits(in info, cell, mask, in origin, in unit, t, Math.Min(tMaxX, Math.Min(tMaxY, tMaxZ)), maxDistance, normal, out hit))
            {
                return hit;
            }
        }
    }

    /// <inheritdoc />
    public void CollectCollisionBoxes(in Aabb box, List<Aabb> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        box.CellRange(out Int3 first, out Int3 last);
        int y0 = Math.Max(first.Y, _layout.MinY);
        int y1 = Math.Min(last.Y, _layout.MaxY - 1);
        if (_materials.HasSmooth)
        {
            y0 = Math.Max(y0 - 1, _layout.MinY); // a smooth top can lie wholly in the cell above the one that has it
            CollectSmoothBoxes(in box, output, new Int3(first.X, y0, first.Z), new Int3(last.X, y1, last.Z));
            return;
        }

        for (int x = first.X; x <= last.X; x++)
        {
            for (int z = first.Z; z <= last.Z; z++)
            {
                // Consecutive colliding cells in a column are merged into one box while they are contiguous
                // (the previous top equals the next bottom). A partly filled cell ends the run.
                bool open = false;
                double runBottom = 0;
                double runTop = 0;
                for (int y = y0; y <= y1; y++)
                {
                    var c = new Int3(x, y, z);
                    CellInfo info = Cell(c);
                    if (info.ObjectId == 0 && !_materials.HasCollision(info.Material))
                    {
                        FlushRun(in box, output, x, z, open, runBottom, runTop);
                        open = false;
                        continue;
                    }

                    double top = info.Fill == 0 || info.ObjectId != 0 ? y + 1.0 : y + info.Fill / (double)Fixed.UnitsPerMetre;
                    if (open && runTop == y)
                    {
                        runTop = top;
                    }
                    else
                    {
                        FlushRun(in box, output, x, z, open, runBottom, runTop);
                        open = true;
                        runBottom = y;
                        runTop = top;
                    }
                }

                FlushRun(in box, output, x, z, open, runBottom, runTop);
            }
        }
    }

    private static void FlushRun(in Aabb box, List<Aabb> output, int x, int z, bool open, double bottom, double top)
    {
        if (!open || top <= bottom) return;
        var b = new Aabb(new Double3(x, bottom, z), new Double3(x + 1, top, z + 1));
        if (b.Intersects(in box))
        {
            output.Add(b);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// The region must be loaded when a host stores this world; the call throws <see cref="InvalidOperationException"/> otherwise.
    /// A column that ends up as it was generated is natural again, as after <see cref="SetSurface"/>.
    /// </remarks>
    public void SetColumn(int x, int z, ReadOnlySpan<TerrainSpan> spans)
    {
        ChunkPos pos = WorldLayout.ChunkOf(x, z);
        CheckRegionEdit?.Invoke(WorldLayout.RegionOfChunk(pos), nameof(SetColumn));
        ColumnOverlay.ValidateSorted(spans);
        for (int i = 0; i < spans.Length; i++)
        {
            TerrainSpan s = spans[i];
            if (s.Bottom < _layout.MinY || s.Top > _layout.MaxY)
            {
                throw new ArgumentOutOfRangeException(nameof(spans), "Span lies outside the layout.");
            }

            RequireMaterial(s.Material, nameof(spans));
            RequireMaterial(s.Fluid, nameof(spans));
        }

        if (ColumnEdited is not null) RememberColumn(x, z);
        ChunkData? chunk = TryGetChunk(pos);
        int column = ColumnOf(x, z);
        if (_materials.HasMissing && KeepsMissing(x, z, spans))
        {
            chunk = EnsureChunk(pos); // everything is written except the placeholders
        }
        else if (IsNatural(x, z, spans))
        {
            if (chunk?.Overlay is not { } overlay || !overlay.HasRecord(column)) return;
            overlay.Remove(column);
        }
        else if (spans.IsEmpty)
        {
            // Empty input means an all-air column: an explicit full-height air span keeps it materialised.
            _singleSpan[0] = TerrainSpan.Make(_layout.MinY, _layout.MaxY, default, default);
            WriteColumn(chunk ??= EnsureChunk(pos), column, _singleSpan);
        }
        else
        {
            WriteColumn(chunk ??= EnsureChunk(pos), column, WithValidFills(spans));
        }

        Touch(chunk, pos, ChunkLayers.Terrain | ChunkLayers.Fluid);
        if (ColumnEdited is null) return;
        int first = int.MaxValue;
        int last = -1;
        CompareColumn(x, z, ref first, ref last);
        RaiseColumnEdited(x, z, first, last);
    }

    /// <summary>True when these spans are the generated terrain of a column.</summary>
    private bool IsNatural(int x, int z, ReadOnlySpan<TerrainSpan> spans)
    {
        ColumnScratch column = Scratch();
        ColumnScratch generated = _generated ??= new ColumnScratch(_layout.Height);
        column.Clear();
        foreach (TerrainSpan s in WithValidFills(spans)) column.Set(_layout, s);
        DecodeGenerated(x, z, generated);
        return column.SameAs(generated);
    }

    /// <summary>Keeps the terrain of a column for a comparison.</summary>
    private void RememberColumn(int x, int z)
    {
        DecodeColumn(x, z, _before ??= new ColumnScratch(_layout.Height));
    }

    /// <summary>Widens a range of cells, counted from the lowest one of the layout, by those that differ from before.</summary>
    private void CompareColumn(int x, int z, ref int first, ref int last)
    {
        ColumnScratch now = Scratch();
        DecodeColumn(x, z, now);
        CompareColumn(now, ref first, ref last);
    }

    private void CompareColumn(ColumnScratch now, ref int first, ref int last)
    {
        for (int i = 0; i < now.Height; i++)
        {
            if (now.SameCell(_before!, i)) continue;
            first = Math.Min(first, i);
            last = Math.Max(last, i);
        }
    }

    private void RaiseColumnEdited(int x, int z, int first, int last)
    {
        if (last >= 0) ColumnEdited?.Invoke(new Int3(x, _layout.MinY + first, z), last - first + 1);
    }

    /// <inheritdoc />
    public void SetSpan(Int3 cell, MaterialId material, MaterialId fluid) => SetSpan(cell, material, fluid, 0);

    /// <inheritdoc />
    public void SetSpan(Int3 cell, MaterialId material, MaterialId fluid, byte fill)
    {
        RequireInLayout(cell.Y);
        RequireMaterial(material, nameof(material));
        RequireMaterial(fluid, nameof(fluid));
        if (_materials.HasMissing)
        {
            TerrainAt(cell, out MaterialId oldMaterial, out MaterialId oldFluid);
            if ((_materials.IsMissing(oldMaterial) && material != oldMaterial) || (_materials.IsMissing(oldFluid) && fluid != oldFluid))
            {
                return;
            }
        }

        WriteSpan(cell, material, fluid, fill);
    }

    private void WriteSpan(Int3 cell, MaterialId material, MaterialId fluid, byte fill, bool report = true)
    {
        ChunkPos pos = WorldLayout.ChunkOf(cell);
        ChunkData chunk = EnsureChunk(pos);
        int i = cell.Y - _layout.MinY;
        ColumnScratch column = Scratch();
        DecodeColumn(cell.X, cell.Z, column);

        bool fluidChanged = column.Fluids[i] != fluid;
        if (!_materials.IsLayered(material))
        {
            fill = column.Materials[i] == material ? column.Fills[i] : (byte)0; // that of a material that was layered is not visible
        }
        else if (!column.IsOpen(i))
        {
            fill = 0;
        }

        if (column.Materials[i] == material && column.Fills[i] == fill && !fluidChanged)
        {
            if (report) CellWritten?.Invoke(cell, ChunkLayers.Terrain | ChunkLayers.Fluid, false);
            return;
        }

        // Land on a partly filled cell makes that one full, so the call changes two cells.
        bool closesBelow = !material.IsAir && i > 0 && column.Fills[i - 1] != 0 && _materials.IsLayered(column.Materials[i - 1]);
        column.Set(i, material, fluid, fill);
        WriteColumn(chunk, ColumnOf(cell.X, cell.Z), Encode(column));
        Touch(chunk, pos, fluidChanged ? ChunkLayers.Terrain | ChunkLayers.Fluid : ChunkLayers.Terrain);
        if (report) CellWritten?.Invoke(cell, ChunkLayers.Terrain | ChunkLayers.Fluid, false);
        CellEdited?.Invoke(cell);
        if (closesBelow) CellEdited?.Invoke(cell - Int3.UnitY);
    }

    /// <inheritdoc />
    public void SetBlock(Int3 cell, BlockStateId state)
    {
        RequireInLayout(cell.Y);
        if (!state.IsNone && state.Value >= _materials.BlockStateCount)
        {
            throw new ArgumentOutOfRangeException(nameof(state), "Unknown block state.");
        }

        if (_materials.HasMissing && BlockAt(cell) != state && (state.IsNone ? _materials.IsMissing(BlockAt(cell)) : IsMissing(cell)))
        {
            return;
        }

        WriteBlock(cell, state);
    }

    private void WriteBlock(Int3 cell, BlockStateId state)
    {
        ChunkPos pos = WorldLayout.ChunkOf(cell);
        ChunkData chunk = EnsureChunk(pos);
        int section = _layout.SectionIndex(cell.Y);
        int index = BlockIndex(cell);
        BlockSection? blocks = chunk.Sections[section];
        if (blocks == null)
        {
            if (state.IsNone)
            {
                CellWritten?.Invoke(cell, ChunkLayers.Blocks, false);
                return;
            }

            blocks = new BlockSection();
            chunk.Sections[section] = blocks;
        }

        if (blocks.Get(index) == state)
        {
            CellWritten?.Invoke(cell, ChunkLayers.Blocks, false);
            return;
        }

        blocks.Set(index, state);
        Touch(chunk, pos, ChunkLayers.Blocks);
        CellWritten?.Invoke(cell, ChunkLayers.Blocks, false);
        CellEdited?.Invoke(cell);
    }

    /// <inheritdoc />
    public MaterialId Excavate(Int3 cell)
    {
        RequireInLayout(cell.Y);
        TerrainAt(cell, out MaterialId terrain, out MaterialId fluid);
        BlockStateId block = BlockAt(cell);
        MaterialId removed = block.IsNone ? terrain : _materials.BlockMaterial(block);

        if (!block.IsNone)
        {
            WriteBlock(cell, default);
        }

        if (!terrain.IsAir || !fluid.IsAir)
        {
            WriteSpan(cell, MaterialId.Air, MaterialId.Air, 0);
        }

        CellWritten?.Invoke(cell, ChunkLayers.Terrain | ChunkLayers.Fluid | ChunkLayers.Blocks, true);
        return removed;
    }

    /// <summary>
    /// Clears any block state at the cell (leaving <see cref="BlockStateId.None"/>) and sets its terrain material to
    /// <paramref name="material"/> with air fluid. Terrain-only by design: the block state is not derived from the material.
    /// </summary>
    /// <inheritdoc />
    public void Fill(Int3 cell, MaterialId material)
    {
        RequireInLayout(cell.Y);
        RequireMaterial(material, nameof(material));
        if (IsMissing(cell)) return;
        if (!BlockAt(cell).IsNone)
        {
            SetBlock(cell, default);
        }

        SetSpan(cell, material, MaterialId.Air);
        CellWritten?.Invoke(cell, ChunkLayers.Terrain | ChunkLayers.Fluid | ChunkLayers.Blocks, false);
    }

    /// <inheritdoc />
    /// <remarks>The region must be loaded when a host stores this world; the call throws <see cref="InvalidOperationException"/> otherwise.</remarks>
    public void RevertColumn(int x, int z)
    {
        ChunkPos pos = WorldLayout.ChunkOf(x, z);
        CheckRegionEdit?.Invoke(WorldLayout.RegionOfChunk(pos), nameof(RevertColumn));
        ChunkData? chunk = TryGetChunk(pos);
        if (chunk == null)
        {
            return;
        }

        int column = ColumnOf(x, z);
        int lx = WorldLayout.CellToLocal(x);
        int lz = WorldLayout.CellToLocal(z);
        ChunkLayers changed = ChunkLayers.None;
        int first = int.MaxValue;
        int last = -1;
        if (chunk.Overlay != null && chunk.Overlay.HasRecord(column))
        {
            if (ColumnEdited is not null) RememberColumn(x, z);
            if (!_materials.HasMissing || !KeepsMissing(x, z, default, generated: true)) chunk.Overlay.Remove(column);
            changed |= ChunkLayers.Terrain | ChunkLayers.Fluid;
            if (ColumnEdited is not null) CompareColumn(x, z, ref first, ref last);
        }

        for (int s = 0; s < chunk.Sections.Length; s++)
        {
            BlockSection? blocks = chunk.Sections[s];
            if (blocks == null)
            {
                continue;
            }

            for (int ly = 0; ly < WorldLayout.SectionHeight; ly++)
            {
                int index = BlockSection.IndexOf(lx, ly, lz);
                if (!blocks.Get(index).IsNone && !_materials.IsMissing(blocks.Get(index)))
                {
                    blocks.Set(index, default);
                    changed |= ChunkLayers.Blocks;
                    first = Math.Min(first, s * WorldLayout.SectionHeight + ly);
                    last = Math.Max(last, s * WorldLayout.SectionHeight + ly);
                }
            }
        }

        if (changed != ChunkLayers.None)
        {
            Touch(chunk, pos, changed);
            RaiseColumnEdited(x, z, first, last);
        }
    }

    /// <inheritdoc />
    /// <remarks>The region must be loaded when a host stores this world; the call throws <see cref="InvalidOperationException"/> otherwise.</remarks>
    public bool AddObject(Int3 cell, int entity)
    {
        RequireInLayout(cell.Y);
        ChunkPos pos = WorldLayout.ChunkOf(cell);
        CheckRegionEdit?.Invoke(WorldLayout.RegionOfChunk(pos), nameof(AddObject));
        ChunkData chunk = EnsureChunk(pos);
        chunk.Objects ??= new CellIndex();
        if (!chunk.Objects.Add(cell.X, cell.Y, cell.Z, entity))
        {
            return false;
        }

        Touch(chunk, pos, ChunkLayers.Objects);
        CellEdited?.Invoke(cell);
        return true;
    }

    /// <inheritdoc />
    /// <remarks>The region must be loaded when a host stores this world; the call throws <see cref="InvalidOperationException"/> otherwise.</remarks>
    public bool RemoveObject(Int3 cell, int entity)
    {
        RequireInLayout(cell.Y);
        ChunkPos pos = WorldLayout.ChunkOf(cell);
        CheckRegionEdit?.Invoke(WorldLayout.RegionOfChunk(pos), nameof(RemoveObject));
        ChunkData? chunk = TryGetChunk(pos);
        if (chunk?.Objects == null || !chunk.Objects.Remove(cell.X, cell.Y, cell.Z, entity))
        {
            return false;
        }

        Touch(chunk, pos, ChunkLayers.Objects);
        CellEdited?.Invoke(cell);
        return true;
    }

    /// <summary>Returns true when the chunk holds any overlay, block or object delta.</summary>
    public bool HasDelta(ChunkPos pos) => TryGetChunk(pos) != null;

    /// <summary>
    /// Appends the positions of every chunk that holds a delta to <paramref name="output"/>, sorted by
    /// <see cref="ChunkPos.Key"/>. Returns the number appended. Allocates only when the scratch buffer grows.
    /// </summary>
    public int CopyChunkPositions(List<ChunkPos> output)
    {
        int n = CollectKeys(false, default);
        AppendScratch(output, n);
        return n;
    }

    /// <summary>As <see cref="CopyChunkPositions(List{ChunkPos})"/>, restricted to one region.</summary>
    public int CopyChunkPositions(RegionPos region, List<ChunkPos> output)
    {
        int n = CollectKeys(true, region);
        AppendScratch(output, n);
        return n;
    }

    /// <summary>
    /// Drops a chunk's delta from memory entirely (overlay, blocks, objects) so it reverts to the
    /// procedural base. This is a residency operation and records no journal changes.
    /// </summary>
    public void UnloadChunk(ChunkPos pos)
    {
        _chunks.Remove(pos.Key);
        _landVersion++;
    }

    /// <summary>Drops every chunk delta in <paramref name="region"/> without recording journal changes.</summary>
    public void UnloadRegion(RegionPos region)
    {
        int n = CollectKeys(true, region);
        for (int i = 0; i < n; i++)
        {
            _chunks.Remove(_keyScratch[i]);
        }

        _landVersion++;
    }

    private int CollectKeys(bool filter, RegionPos region)
    {
        if (_keyScratch.Length < _chunks.Count)
        {
            _keyScratch = new long[Math.Max(_chunks.Count, _keyScratch.Length * 2)];
        }

        int n = 0;
        foreach (KeyValuePair<long, ChunkData> entry in _chunks)
        {
            if (filter && WorldLayout.RegionOfChunk(ChunkPos.FromKey(entry.Key)) != region)
            {
                continue;
            }

            _keyScratch[n++] = entry.Key;
        }

        Array.Sort(_keyScratch, 0, n);
        return n;
    }

    private void AppendScratch(List<ChunkPos> output, int count)
    {
        for (int i = 0; i < count; i++)
        {
            output.Add(ChunkPos.FromKey(_keyScratch[i]));
        }
    }

    /// <summary>
    /// Captures immutable snapshots of the chunk at <paramref name="center"/> and its eight neighbours.
    /// Chunks that do not exist yet are omitted; readers treat them as natural terrain.
    /// </summary>
    public SnapshotSet CaptureSnapshots(ChunkPos center)
    {
        var map = new LongMap<ChunkSnapshot>();
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                var pos = new ChunkPos(center.X + dx, center.Z + dz);
                ChunkData? chunk = TryGetChunk(pos);
                if (chunk != null)
                {
                    map[pos.Key] = ChunkSnapshot.Capture(chunk, _layout);
                }
            }
        }

        return new SnapshotSet(map);
    }

    /// <summary>An immutable copy of one chunk, or null when it holds no delta.</summary>
    public ChunkSnapshot? CaptureChunk(ChunkPos pos) => TryGetChunk(pos) is { } chunk ? ChunkSnapshot.Capture(chunk, _layout) : null;

    /// <summary>The highest stamp of one chunk, as in what <see cref="CaptureChunk"/> gives, without a copy. False when it holds no delta.</summary>
    public bool TryGetChunkVersion(ChunkPos pos, out ulong version)
    {
        version = 0;
        if (TryGetChunk(pos) is not { } chunk) return false;
        foreach (ulong stamp in chunk.Stamps) version = Math.Max(version, stamp);
        return true;
    }

    /// <summary>Returns the changes since the previous seal and starts a new change set.</summary>
    public ChangeSet Seal() => _journal.Seal();

    /// <summary>What a ray hits between its entry into a cell and its exit from it.</summary>
    /// <param name="info">Content of the cell.</param>
    /// <param name="cell">The cell.</param>
    /// <param name="mask">What to hit.</param>
    /// <param name="origin">Start of the ray.</param>
    /// <param name="direction">Its unit direction.</param>
    /// <param name="entry">Distance at which it enters the cell.</param>
    /// <param name="exit">Distance at which it leaves the cell.</param>
    /// <param name="maxDistance">Length of the ray.</param>
    /// <param name="normal">The entered face, zero for the first cell.</param>
    /// <param name="hit">The hit.</param>
    private bool Hits(in CellInfo info, Int3 cell, MaterialFlags mask, in Double3 origin, in Double3 direction, double entry, double exit, double maxDistance, Int3 normal,
        out RaycastHit hit)
    {
        bool land = (info.ObjectId != 0 && (mask & MaterialFlags.Solid) != MaterialFlags.None)
            || (!info.Material.IsAir && (_materials.Material(info.Material).Flags & mask) != MaterialFlags.None);
        double surface = double.NegativeInfinity; // distance at which the ray comes down on the filled part
        if (land && info.Fill != 0 && info.ObjectId == 0)
        {
            double height = cell.Y + info.Fill / (double)Fixed.UnitsPerMetre - origin.Y;
            double dy = direction.Y;
            bool above = dy < 0 ? height / dy > entry : dy * entry > height;
            if (above) surface = dy < 0 ? height / dy : double.PositiveInfinity;
        }

        if (land && double.IsNegativeInfinity(surface))
        {
            hit = new RaycastHit(true, cell, normal, origin + (direction * entry), entry, info.Material);
            return true;
        }

        if (!info.Fluid.IsAir && (_materials.Material(info.Fluid).Flags & mask) != MaterialFlags.None)
        {
            hit = new RaycastHit(true, cell, normal, origin + (direction * entry), entry, info.Fluid);
            return true;
        }

        if (land && surface <= exit && surface <= maxDistance)
        {
            hit = new RaycastHit(true, cell, new Int3(0, 1, 0), origin + (direction * surface), surface, info.Material);
            return true;
        }

        hit = RaycastHit.Miss;
        return false;
    }

    /// <summary>Terrain-layer material and fluid (overlay, else base field), ignoring blocks and objects.</summary>
    private void TerrainAt(Int3 cell, out MaterialId material, out MaterialId fluid) =>
        TerrainAt(cell, TryGetChunk(WorldLayout.ChunkOf(cell)), out material, out fluid);

    private void TerrainAt(Int3 cell, ChunkData? chunk, out MaterialId material, out MaterialId fluid)
    {
        if (chunk?.Overlay != null)
        {
            int column = ColumnOf(cell.X, cell.Z);
            if (chunk.Overlay.HasRecord(column))
            {
                if (chunk.Overlay.TryGetSpanAt(column, cell.Y, out TerrainSpan span))
                {
                    material = span.Material;
                    fluid = span.Fluid;
                }
                else
                {
                    material = MaterialId.Air;
                    fluid = MaterialId.Air;
                }

                return;
            }
        }

        if (Terrain != null)
        {
            ChunkPos cp = WorldLayout.ChunkOf(cell);
            if (Terrain.TryGetColumn(cp.X, cp.Z, out TerrainColumn? terrain) && terrain!.ContainsY(cell.Y))
            {
                int lx = WorldLayout.CellToLocal(cell.X);
                int lz = WorldLayout.CellToLocal(cell.Z);
                material = terrain.MaterialAt(lx, cell.Y, lz);
                fluid = terrain.FluidAt(lx, cell.Y, lz);
                return;
            }
        }

        _cache.Sample(_field, cell.X, cell.Z, out ColumnSample sample);
        material = _field.MaterialAt(cell.X, cell.Y, cell.Z, in sample);
        fluid = _field.FluidAt(cell.X, cell.Y, cell.Z, in sample);
    }

    private BlockStateId BlockAt(Int3 cell)
    {
        ChunkData? chunk = TryGetChunk(WorldLayout.ChunkOf(cell));
        BlockSection? section = chunk?.Sections[_layout.SectionIndex(cell.Y)];
        return section == null ? default : section.Get(BlockIndex(cell));
    }

    private void WriteColumn(ChunkData chunk, int column, ReadOnlySpan<TerrainSpan> spans)
    {
        chunk.Overlay ??= new ColumnOverlay();
        chunk.Overlay.SetSpans(column, spans);
    }

    /// <summary>
    /// Replaces a chunk's delta wholesale (used by deserialization). Does not touch the change journal.
    /// Raises the stamp counter so later edits stay newer than restored stamps.
    /// </summary>
    internal void InstallChunk(ChunkData chunk)
    {
        ulong max = _stamp;
        foreach (ulong st in chunk.Stamps)
            if (st > max) max = st;
        _stamp = max;

        bool empty = chunk.Overlay == null || chunk.Overlay.RecordCount == 0;
        empty &= chunk.Objects == null || chunk.Objects.Count == 0;
        for (int i = 0; empty && i < chunk.Sections.Length; i++)
            empty = chunk.Sections[i] == null;
        foreach (ulong st in chunk.Stamps)
            empty &= st == 0;

        if (empty) _chunks.Remove(chunk.Pos.Key);
        else _chunks[chunk.Pos.Key] = chunk;
        _landVersion++;
    }

    /// <summary>
    /// Replaces a column but keeps the cells that hold a placeholder. False, with nothing done, when there is none.
    /// </summary>
    /// <param name="x">Column.</param>
    /// <param name="z">Column.</param>
    /// <param name="spans">New content.</param>
    /// <param name="generated">Take the generated terrain instead of <paramref name="spans"/>.</param>
    private bool KeepsMissing(int x, int z, ReadOnlySpan<TerrainSpan> spans, bool generated = false)
    {
        ColumnScratch column = Scratch();
        DecodeColumn(x, z, column);
        var kept = new List<(int Index, MaterialId Material, MaterialId Fluid, byte Fill)>();
        for (int i = 0; i < column.Height; i++)
        {
            if (IsKept(column, i)) kept.Add((i, column.Materials[i], column.Fluids[i], column.Fills[i]));
        }

        if (kept.Count == 0) return false;
        if (generated)
        {
            DecodeGenerated(x, z, column);
        }
        else
        {
            column.Clear();
            foreach (TerrainSpan s in WithValidFills(spans)) column.Set(_layout, s);
        }

        foreach ((int index, MaterialId material, MaterialId fluid, byte fill) in kept) column.Set(index, material, fluid, fill);
        WriteColumn(EnsureChunk(WorldLayout.ChunkOf(x, z)), ColumnOf(x, z), Encode(column));
        return true;
    }

    private ChunkData? TryGetChunk(ChunkPos pos)
    {
        if (_chunks.TryGetValue(pos.Key, out ChunkData chunk))
        {
            return chunk;
        }

        return null;
    }

    private ChunkData EnsureChunk(ChunkPos pos)
    {
        ChunkData? existing = TryGetChunk(pos);
        if (existing != null)
        {
            return existing;
        }

        var chunk = new ChunkData(pos, _layout.SectionCount);
        _chunks[pos.Key] = chunk;
        return chunk;
    }

    /// <summary>Issues the next stamp and records it on every layer in <paramref name="layers"/>.</summary>
    private void Touch(ChunkData chunk, ChunkPos pos, ChunkLayers layers)
    {
        ulong stamp = ++_stamp;
        _landVersion++;
        for (int i = 0; i < chunk.Stamps.Length; i++)
        {
            if ((layers & (ChunkLayers)(1 << i)) != ChunkLayers.None)
            {
                chunk.Stamps[i] = stamp;
            }
        }

        _journal.Mark(pos, layers);
    }

    private int BlockIndex(Int3 cell) =>
        BlockSection.IndexOf(WorldLayout.CellToLocal(cell.X), WorldLayout.CellToLocal(cell.Y - _layout.MinY), WorldLayout.CellToLocal(cell.Z));

    private int ColumnOf(int x, int z) =>
        WorldLayout.ColumnIndex(WorldLayout.CellToLocal(x), WorldLayout.CellToLocal(z));

    private void RequireInLayout(int y)
    {
        if (!_layout.ContainsY(y))
        {
            throw new ArgumentOutOfRangeException("cell", "Cell y " + y + " is outside " + _layout + ".");
        }
    }

    private void RequireMaterial(MaterialId id, string name)
    {
        if (!_materials.Contains(id))
        {
            throw new ArgumentException("Unknown material " + id.Value + ".", name);
        }
    }
}

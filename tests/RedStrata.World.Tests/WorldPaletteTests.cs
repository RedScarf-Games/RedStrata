using System;
using System.Collections.Generic;
using System.Linq;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Testing;
using RedStrata.World.Fluids;
using RedStrata.World.Serialization;
using RedStrata.World.Voxels;

namespace RedStrata.World.Tests;

/// <summary>Stored numbers keep their meaning when the content of a game changes, and nothing replaces content that is gone.</summary>
public static class WorldPaletteTests
{
    private const MaterialFlags Solid = MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision;

    private static MaterialRegistry Registry(params string[] materials)
    {
        var registry = new MaterialRegistry();
        foreach (string key in materials)
        {
            MaterialId id = registry.RegisterMaterial(key, key.StartsWith("w", StringComparison.Ordinal) ? MaterialFlags.Fluid : Solid);
            registry.RegisterBlockState(key + "_block", id);
        }

        registry.Freeze();
        return registry;
    }

    private static byte[] Bytes(WorldPalette palette)
    {
        using var w = new ByteWriter();
        palette.Write(w);
        return w.ToArray();
    }

    private static WorldPalette Read(byte[] bytes)
    {
        var r = new ByteReader(bytes);
        WorldPalette palette = WorldPalette.Read(ref r);
        r.ExpectEnd();
        return palette;
    }

    private static MaterialId Material(MaterialRegistry r, string key) => r.TryGetMaterial(key, out MaterialId id) ? id : throw new InvalidOperationException(key);

    [Test]
    public static void TheContentHashHoldsAllThatARegistrySays()
    {
        var seen = new HashSet<ulong>();
        static MaterialRegistry Make(params (string Key, MaterialFlags Flags)[] materials)
        {
            var made = new MaterialRegistry();
            foreach ((string key, MaterialFlags flags) in materials) made.RegisterMaterial(key, flags);
            return made;
        }

        var a = ("a", Solid);
        var b = ("b", Solid);
        Assert.True(seen.Add(Make().ContentHash()));
        Assert.True(seen.Add(Make(a).ContentHash()));
        Assert.True(seen.Add(Make(a, b).ContentHash()));
        Assert.True(seen.Add(Make(b, a).ContentHash()), "the order gives the ids");
        Assert.True(seen.Add(Make(("ab", Solid)).ContentHash()));
        for (int flag = 1; flag < 32; flag <<= 1) Assert.True(seen.Add(Make(a, ("b", Solid ^ (MaterialFlags)flag)).ContentHash()), "flag " + flag);
        Assert.True(seen.Add(Make(a, ("b", Solid | MaterialFlags.Layered | MaterialFlags.Smooth)).ContentHash()));

        foreach ((string key, int material) in new[] { ("x", 1), ("y", 1), ("x", 2), ("x", 0) })
        {
            MaterialRegistry blocks = Make(a, b);
            blocks.RegisterBlockState(key, new MaterialId((ushort)material));
            Assert.True(seen.Add(blocks.ContentHash()), key + " of " + material);
        }

        // Peers on other platforms and in other builds get this number too. Another one means a new SessionMessages.EngineWireVersion.
        Assert.Equal(7274984006198455795UL, Registry("a", "w").ContentHash());
    }

    [Test]
    public static void PlaceholdersOfAWorldAreNotInTheContentHash()
    {
        var palette = new WorldPalette();
        Assert.True(palette.Bind(Registry("a", "b"), out _, out _));
        MaterialRegistry game = Registry("a");
        palette.Bind(game, out MaterialRegistry bound, out _);
        Assert.True(bound.HasMissing);
        Assert.Equal(game.ContentHash(), bound.ContentHash());
    }

    [Test]
    public static void NumbersFollowTheKeys()
    {
        var palette = new WorldPalette();
        MaterialRegistry first = Registry("a", "b", "w");
        Assert.True(palette.Bind(first, out MaterialRegistry same, out IdTranslation ids));
        Assert.True(ReferenceEquals(first, same));
        Assert.Throws<ArgumentException>(() => new MaterialRegistry().RegisterBlockState("none", MaterialId.Air));
        for (ushort i = 0; i < first.MaterialCount; i++) Assert.Equal(i, ids.Store(new MaterialId(i)), "a new world stores the ids themselves");

        palette = Read(Bytes(palette));
        MaterialRegistry second = Registry("w", "c", "a");
        Assert.True(palette.Bind(second, out MaterialRegistry bound, out ids));
        Assert.True(bound.HasMissing);
        Assert.SequenceEqual(new[] { "b", "b_block" }, bound.MissingKeys().ToArray());
        Assert.False(bound.TryGetMaterial("b", out _), "nobody builds with it");
        Assert.False(second.HasMissing, "the registry of the game was changed");
        Assert.True(ids.TryMaterial(1, out MaterialId a) && a == Material(second, "a"));
        Assert.True(ids.TryMaterial(2, out MaterialId gone) && bound.IsMissing(gone));
        Assert.Equal(Solid, bound.Material(gone).Flags);
        Assert.True(ids.TryBlock(2, out BlockStateId goneBlock) && bound.IsMissing(goneBlock) && bound.BlockMaterial(goneBlock) == gone);
        Assert.Equal((ushort)4, ids.Store(Material(second, "c")), "a new key goes to the end");
        Assert.False(ids.TryMaterial(5, out _));
        for (ushort i = 0; i < palette.MaterialCount; i++) Assert.True(ids.TryMaterial(i, out MaterialId id) && ids.Store(id) == i);
        for (ushort i = 0; i < palette.BlockCount; i++) Assert.True(ids.TryBlock(i, out BlockStateId id) && ids.Store(id) == i);

        palette = Read(Bytes(palette));
        Assert.False(palette.Bind(Registry("c", "b", "w", "a"), out bound, out _), "all keys are known");
        Assert.False(bound.HasMissing);
    }

    [Test]
    public static void ChangedFlagsAreStored()
    {
        var palette = new WorldPalette();
        palette.Bind(Registry("a"), out _, out _);
        var other = new MaterialRegistry();
        other.RegisterMaterial("b", Solid);
        other.RegisterBlockState("a_block", other.RegisterMaterial("a", MaterialFlags.None));
        other.Freeze();
        Assert.True(palette.Bind(other, out _, out _));
        Assert.True(Read(Bytes(palette)).Bind(Registry(), out MaterialRegistry bound, out IdTranslation ids) == false);
        Assert.True(ids.TryMaterial(1, out MaterialId a));
        Assert.Equal(MaterialFlags.None, bound.Material(a).Flags);
    }

    [Test]
    public static void BrokenPalettesThrowWireFormat()
    {
        var palette = new WorldPalette();
        palette.Bind(Registry("a", "b"), out _, out _);
        byte[] good = Bytes(palette);
        for (int n = 0; n < good.Length; n++) Refuses(good[..n]);
        for (int at = 0; at < good.Length; at++)
        {
            for (int bit = 0; bit < 8; bit++)
            {
                byte[] bad = (byte[])good.Clone();
                bad[at] ^= (byte)(1 << bit);
                try
                {
                    Read(bad).Bind(Registry("a"), out _, out _); // another key or flag may be what the file says
                }
                catch (WireFormatException)
                {
                }
            }
        }

        Refuses(Custom(["air", "a", "a"], [("none", 0)]));
        Refuses(Custom(["air", ""], [("none", 0)]));
        Refuses(Custom(["a"], [("none", 0)]));
        Refuses(Custom(["air"], [("none", 0), ("x", 1)]));
        Refuses(Custom(["air"], [("x", 0)]));
        Refuses(Custom([], []));
        Refuses(Custom(["air", new string('k', WorldPalette.MaxKeyBytes + 1)], [("none", 0)]));
        Refuses([0xFF, 0xFF, 0xFF, 0xFF, 0x0F]);

        static void Refuses(byte[] bytes) => Assert.Throws<WireFormatException>(() => Read(bytes));

        static byte[] Custom(string[] materials, (string Key, int Material)[] blocks)
        {
            using var w = new ByteWriter();
            w.WriteVarU32((uint)materials.Length);
            foreach (string key in materials)
            {
                w.WriteString(key);
                w.WriteU8(0);
            }

            w.WriteVarU32((uint)blocks.Length);
            foreach ((string key, int material) in blocks)
            {
                w.WriteString(key);
                w.WriteVarU32((uint)material);
            }

            return w.ToArray();
        }
    }

    /// <summary>A world with a placeholder in terrain, fluid and block, and a floor of the known material "a" below Y 0.</summary>
    private static VoxelWorld WithMissing(out MaterialId known, out MaterialId water, out MaterialId rock, out MaterialId goneWater, out BlockStateId block)
    {
        var palette = new WorldPalette();
        palette.Bind(Registry("rock", "water", "a", "w"), out _, out _);
        palette.Bind(Registry("a", "w"), out MaterialRegistry bound, out IdTranslation ids);
        ids.TryMaterial(1, out rock);
        ids.TryMaterial(2, out goneWater);
        ids.TryBlock(1, out block);
        known = Material(bound, "a");
        water = Material(bound, "w");
        return new VoxelWorld(WorldLayout.Standard, bound, new FlatField(Fixed.FromCells(0), known, 0, 0));
    }

    [Test]
    public static void OnlyExcavateRemovesAPlaceholder()
    {
        VoxelWorld world = WithMissing(out MaterialId known, out MaterialId water, out MaterialId rock, out MaterialId goneWater, out BlockStateId goneBlock);
        world.Materials.TryGetBlockState("a_block", out BlockStateId knownBlock);
        var cells = new Int3[] { new(1, 5, 1), new(1, -5, 1), new(1, 7, 1) };
        world.SetSpan(cells[0], rock, MaterialId.Air);
        world.SetSpan(cells[1], MaterialId.Air, goneWater);
        world.SetBlock(cells[2], goneBlock);
        CellInfo[] before = cells.Select(world.Cell).ToArray();
        foreach (Int3 cell in cells) Assert.True(world.IsMissing(cell));
        Assert.False(world.IsMissing(new Int3(1, 6, 1)));

        for (int i = 0; i < cells.Length; i++)
        {
            foreach (Action write in new Action[]
            {
                () => world.SetSpan(cells[i], known, MaterialId.Air),
                () => world.SetSpan(cells[i], MaterialId.Air, water),
                () => world.SetBlock(cells[i], knownBlock),
                () => world.SetBlock(cells[i], default),
                () => world.Fill(cells[i], known),
                () => world.SetColumn(1, 1, []),
                () => world.SetColumn(1, 1, [TerrainSpan.Make(-32, 40, known, water)]),
                () => world.RevertColumn(1, 1),
            })
            {
                write();
                Assert.Equal(before[0].Material, world.Cell(cells[0]).Material);
                Assert.Equal(before[1].Fluid, world.Cell(cells[1]).Fluid);
                Assert.Equal(before[2].Block, world.Cell(cells[2]).Block);
                Assert.True(cells.All(world.IsMissing));
            }
        }

        Assert.Equal(known, world.Cell(new Int3(1, -6, 1)).Material, "the rest of the column is generated again");
        Assert.Equal(MaterialId.Air, world.Cell(new Int3(1, 6, 1)).Material);
        Assert.True(world.Materials.IsMissing(world.Excavate(cells[0])));
        world.Excavate(cells[1]);
        world.Excavate(cells[2]);
        Assert.False(cells.Any(world.IsMissing));
        world.Fill(cells[0], known);
        Assert.Equal(known, world.Cell(cells[0]).Material);
    }

    [Test]
    public static void FluidNeitherEntersNorLeavesAPlaceholder()
    {
        VoxelWorld world = WithMissing(out _, out MaterialId water, out _, out MaterialId goneWater, out _);
        var lake = new Int3(4, 3, 4);
        world.SetSpan(lake, MaterialId.Air, goneWater);
        var simulator = new FluidSimulator(world, world, new FluidRules(), _ => true);
        simulator.RegionLoaded(new RegionPos(0, 0), [new StoredFluid(lake, goneWater, FluidLevelMap.SourceLevel, true)]);
        simulator.AddSource(lake, water);
        simulator.AddSource(new Int3(3, 3, 4), water);
        simulator.AddSource(new Int3(4, 4, 4), water);
        for (ulong tick = 1; tick < 200; tick++) simulator.Tick(tick, 1000);
        simulator.RemoveSource(lake);
        simulator.Notify(lake);
        for (ulong tick = 200; tick < 300; tick++) simulator.Tick(tick, 1000);
        Assert.Equal(goneWater, world.Cell(lake).Fluid);
        Assert.Equal(water, world.Cell(new Int3(3, 0, 4)).Fluid, "the other source flows");
        var stored = new List<StoredFluid>();
        simulator.CopyRegion(new RegionPos(0, 0), stored);
        Assert.True(stored.Contains(new StoredFluid(lake, goneWater, FluidLevelMap.SourceLevel, true)), "it does not go on when it comes back");
        for (int x = 0; x < 9; x++)
        {
            for (int y = 0; y < 5; y++)
            {
                var cell = new Int3(x, y, 4);
                Assert.True(cell == lake || world.Cell(cell).Fluid != goneWater, "a fluid without rules flowed to " + cell);
            }
        }
    }

    [Test]
    public static void FluidThatStoppedAtARegionBorderFlowsOnWhenTheNextRegionWakes()
    {
        var f = new VoxelFixture();
        VoxelWorld world = f.NewWorld(Fixed.FromCells(0));
        bool open = false;
        var simulator = new FluidSimulator(world, world, new FluidRules(), c => open || c.X < WorldLayout.RegionChunks);
        simulator.AddSource(new Int3(126, 0, 5), f.Water);
        ulong tick = 1;
        for (; tick < 100; tick++) simulator.Tick(tick, 1000);
        open = true;
        for (; tick < 200; tick++) simulator.Tick(tick, 1000);
        Assert.Equal(MaterialId.Air, world.Cell(new Int3(130, 0, 5)).Fluid);
        simulator.RegionStarted(new RegionPos(1, 0));
        for (; tick < 300; tick++) simulator.Tick(tick, 1000);
        Assert.Equal(f.Water, world.Cell(new Int3(130, 0, 5)).Fluid);
    }

    [Test]
    public static void AChunkOfVersion1IsUpgraded()
    {
        var f = new VoxelFixture();
        byte[] old = OldChunk(f);
        var pos = new ChunkPos(-1, 2);
        VoxelWorld world = f.NewWorld(Fixed.FromCells(10));
        var r = new ByteReader(ChunkUpgrade.FromVersion1(old, WorldLayout.Standard.MinY / WorldLayout.SectionHeight));
        ChunkSerializer.Read(ref r, world, pos);
        r.ExpectEnd();
        int minY = WorldLayout.Standard.MinY;
        Assert.Equal(f.PlankState, world.Cell(new Int3(-16, minY + 16, 32)).Block);
        Assert.Equal(-7, world.Cell(new Int3(-15, minY + 40, 34)).ObjectId);
        Assert.Equal(f.Dirt, world.TerrainMaterial(new Int3(-13, 1, 32)));
        Assert.Equal(f.Water, world.Cell(new Int3(-13, 1, 32)).Fluid);

        for (int n = 0; n < old.Length; n++)
        {
            byte[] cut = old[..n];
            Assert.Throws<WireFormatException>(() =>
            {
                var c = new ByteReader(ChunkUpgrade.FromVersion1(cut, minY / 16));
                ChunkSerializer.Read(ref c, f.NewWorld(Fixed.FromCells(10)), pos);
                c.ExpectEnd();
            });
        }
    }

    private static byte[] OldChunk(VoxelFixture f)
    {
        int minY = WorldLayout.Standard.MinY;
        using var w = new ByteWriter();
        w.WriteU8(1);
        w.WriteI32(-1);
        w.WriteI32(2);
        for (int i = 0; i < 4; i++) w.WriteU64(0);
        w.WriteVarU32((uint)WorldLayout.Standard.SectionCount);

        w.WriteVarU32(1); // one section, the second one, with one plank at its first cell
        w.WriteVarU32(1);
        w.WriteU8(1);
        w.WriteVarU32(2);
        w.WriteU16(0);
        w.WriteU16(f.PlankState.Value);
        w.WriteU8(1);
        for (int i = 1; i < BlockSection.Volume / 8; i++) w.WriteU8(0);

        w.WriteVarU32(1); // one object
        w.WriteU8(1);
        w.WriteU8(2);
        w.WriteI32(minY + 40);
        w.WriteI32(-7);

        w.WriteVarU32(1); // one column
        w.WriteU8(3);
        w.WriteVarU32(1);
        w.WriteI16(0);
        w.WriteI16(6);
        w.WriteU16(f.Dirt.Value);
        w.WriteU16(f.Water.Value);
        return w.ToArray();
    }

    [Test]
    public static void FluidLevelsRoundTripAndHostileOnesAreRefused()
    {
        var f = new VoxelFixture();
        VoxelWorld world = f.NewWorld(Fixed.FromCells(0));
        var simulator = new FluidSimulator(world, world, new FluidRules(), _ => true);
        simulator.AddSource(new Int3(-3, 2, -20), f.Water);
        simulator.AddSource(new Int3(-100, 4, -128), f.Water);
        for (ulong tick = 1; tick < 20; tick++) simulator.Tick(tick, 1000);
        var region = new RegionPos(-1, -1);
        byte[] bytes = FluidSerializer.Write(region, simulator, world)!;
        Assert.Equal(null, FluidSerializer.Write(new RegionPos(5, 5), simulator, world));

        IFluidRule copy = new FluidSimulator(world, world, new FluidRules(), _ => true);
        copy.RegionLoaded(region, FluidSerializer.Read(bytes, region, world));
        Assert.SequenceEqual(bytes, FluidSerializer.Write(region, copy, world)!);
        for (ulong tick = 20; tick < 200; tick++) simulator.Tick(tick, 1000);
        for (ulong tick = 1; tick < 200; tick++) copy.Tick(tick, 1000);
        Assert.SequenceEqual(FluidSerializer.Write(region, simulator, world)!, FluidSerializer.Write(region, copy, world)!);

        // A cell that was filled in the meantime takes no level.
        world.SetSpan(new Int3(-3, 2, -20), f.Stone, MaterialId.Air);
        var third = new FluidSimulator(world, world, new FluidRules(), _ => true);
        third.RegionLoaded(region, FluidSerializer.Read(bytes, region, world));
        Assert.False(third.Levels.TryGet(FluidCells.Key(new Int3(-3, 2, -20)), out _));
        third.RegionUnloaded(region);
        Assert.Equal((0, 0), (third.Levels.Count, third.Pending));

        for (int n = 0; n < bytes.Length; n++)
        {
            byte[] cut = bytes[..n];
            Assert.Throws<WireFormatException>(() => FluidSerializer.Read(cut, region, world));
        }

        Assert.Throws<WireFormatException>(() => FluidSerializer.Read(bytes, new RegionPos(0, -1), world));
        for (int at = 0; at < bytes.Length; at++)
        {
            byte[] bad = (byte[])bytes.Clone();
            bad[at] = 0xFF;
            try
            {
                foreach (StoredFluid cell in FluidSerializer.Read(bad, region, world))
                {
                    Assert.True(world.Layout.ContainsY(cell.Cell.Y) && WorldLayout.RegionOfCell(cell.Cell.X, cell.Cell.Z) == region);
                }
            }
            catch (WireFormatException)
            {
            }
        }
    }
}

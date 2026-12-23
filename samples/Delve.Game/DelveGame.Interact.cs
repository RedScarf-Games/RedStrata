using System;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace Delve.Game;

public sealed partial class DelveGame
{
    /// <summary>Melee reach in metres.</summary>
    public const double MeleeReach = 3.5;
    private const double AttackCooldownSeconds = 0.4;
    private const double DigSoundInterval = 0.25;
    private const double RayStep = 0.025;

    private ItemStack _cursor;
    private Int3 _digCell;
    private bool _digActive;
    private double _digProgress;
    private double _digSoundTimer;
    private double _attackCooldown;
    private CraftStation? _openStation;
    private Int3 _openStationCell;

    /// <summary>Stack held by the mouse cursor in the inventory screen.</summary>
    public ItemStack Cursor => _cursor;
    /// <summary>Station whose screen is open, or null.</summary>
    public CraftStation? OpenStation => _openStation;
    /// <summary>Cell of the open station.</summary>
    public Int3 OpenStationCell => _openStationCell;
    /// <summary>Progress (0..1) of the block currently being dug.</summary>
    public double DigProgress => _digActive ? Math.Clamp(_digProgress, 0, 1) : 0;
    /// <summary>The selected hotbar slot.</summary>
    public int SelectedSlot => _selected;

    /// <summary>State of the open furnace, if a furnace screen is open.</summary>
    public FurnaceView? OpenFurnace
    {
        get
        {
            if (_openStation != CraftStation.Furnace) return null;
            return Furnaces.Get(_openStationCell, out FurnaceView v) ? v : null;
        }
    }

    /// <summary>Block the player is looking at, within reach (solid, plant and station blocks; fluids are skipped).</summary>
    public TargetInfo Target
    {
        get
        {
            Double3 eye = _player.Eye;
            Double3 dir = _player.LookDirection;
            Int3 prev = eye.FloorToCell();
            for (double t = RayStep; t <= Reach; t += RayStep)
            {
                var p = new Double3(eye.X + dir.X * t, eye.Y + dir.Y * t, eye.Z + dir.Z * t);
                Int3 cell = p.FloorToCell();
                if (cell == prev) continue;
                if (IsTargetable(cell))
                {
                    return new TargetInfo(cell, Sign(prev, cell), true);
                }
                prev = cell;
            }
            return new TargetInfo(default, default, false);
        }
    }

    /// <summary>Selects a hotbar slot (clamped to 0..8).</summary>
    public void SelectSlot(int i) => _selected = Math.Clamp(i, 0, SlotCount - 1);

    /// <summary>Breaks the target block at once (no timer, no tool wear). Returns false when nothing was broken.</summary>
    public bool TryDig()
    {
        ThrowIfDisposed();
        TargetInfo t = Target;
        if (!t.Valid || !_world.CanEdit(t.Cell)) return false;
        BlockDef def = Content.Block(_materials.KindOf(World.Voxels.Cell(t.Cell).Material));
        if (def.Hardness < 0) return false;
        BreakBlock(t.Cell, def, HeldTool());
        return true;
    }

    /// <summary>Places the selected item's block at the target face. Returns false when not possible.</summary>
    public bool TryPlace()
    {
        ThrowIfDisposed();
        return TryPlaceHeld(Target);
    }

    /// <summary>Crafts <paramref name="times"/> times at the open station (or by hand). Returns the number of crafts done.</summary>
    public int Craft(Recipe recipe, int times)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(recipe);
        if (_phase == GamePhase.Dead) return 0;
        CraftStation station = CraftStation.Hand;
        if (_openStation is CraftStation open && WithinStationRange()) station = open;
        int done = Crafting.TryCraft(Inventory, recipe, station, times);
        if (done > 0)
        {
            Events.Push(new GameEvent(GameEventKind.Crafted, GameSound.Craft, _player.Feet, recipe.Id, done, null));
        }
        return done;
    }

    /// <summary>Clicks an inventory slot with the cursor stack.</summary>
    public void ClickSlot(int slot, bool split)
    {
        ThrowIfDisposed();
        if (_phase == GamePhase.Dead || slot < 0 || slot >= Inventory.Size) return;
        Inventory.Click(slot, ref _cursor, split);
    }

    /// <summary>Clicks a slot of the open furnace (0 input, 1 fuel, 2 output).</summary>
    public void ClickFurnace(int slot)
    {
        ThrowIfDisposed();
        if (_phase == GamePhase.Dead || _openStation != CraftStation.Furnace || slot < 0 || slot > 2) return;
        Furnaces.Click(_openStationCell, slot, ref _cursor);
    }

    /// <summary>Throws the cursor stack in front of the player.</summary>
    public void DropCursor()
    {
        ThrowIfDisposed();
        if (_cursor.IsEmpty) { _cursor = default; return; }
        var dir = new Double3(DetMath.Sin(_player.Yaw), 0, DetMath.Cos(_player.Yaw));
        Double3 eye = _player.Eye;
        var pos = new Double3(eye.X + dir.X * 0.5, eye.Y - 0.3, eye.Z + dir.Z * 0.5);
        SpawnDrop(_cursor, pos, new Double3(dir.X * 4.0, 2.0, dir.Z * 4.0), true);
        _cursor = default;
    }

    /// <summary>Closes the station screen; the cursor stack goes back to the inventory or onto the ground.</summary>
    public void CloseStation()
    {
        _openStation = null;
        if (_cursor.IsEmpty) { _cursor = default; return; }
        int left = Inventory.Add(_cursor.Item, _cursor.Count, _cursor.Durability);
        ItemStack rest = _cursor with { Count = left };
        _cursor = default;
        if (left > 0) { _cursor = rest; DropCursor(); }
    }

    private bool WithinStationRange()
    {
        double dx = _openStationCell.X + 0.5 - _player.Feet.X;
        double dy = _openStationCell.Y + 0.5 - _player.Feet.Y;
        double dz = _openStationCell.Z + 0.5 - _player.Feet.Z;
        return dx * dx + dy * dy + dz * dz <= StationRange * StationRange;
    }

    private void CheckStationRange()
    {
        if (_openStation is not null && !WithinStationRange()) CloseStation();
    }

    private ItemDef? HeldTool()
    {
        ItemStack s = Inventory[_selected];
        if (s.IsEmpty) return null;
        ItemDef def = Content.Item(s.Item);
        return def.Kind == ItemKind.Tool ? def : null;
    }

    private bool IsTargetable(Int3 cell)
    {
        CellInfo c = World.Voxels.Cell(cell);
        if (c.Material.IsAir) return false;
        BlockKind k = _materials.KindOf(c.Material);
        return k != BlockKind.Air && k != BlockKind.Water && k != BlockKind.Lava;
    }

    private static Int3 Sign(Int3 from, Int3 to)
    {
        int dx = Math.Sign(from.X - to.X), dy = Math.Sign(from.Y - to.Y), dz = Math.Sign(from.Z - to.Z);
        if (dx != 0) return new Int3(dx, 0, 0);
        if (dy != 0) return new Int3(0, dy, 0);
        return new Int3(0, 0, dz);
    }

    private void StepInteract(in PlayerInput input, double dt)
    {
        if (_attackCooldown > 0) _attackCooldown -= dt;
        if (!input.Attack) { _digActive = false; _digProgress = 0; return; }
        if (_attackCooldown > 0) return;

        ItemStack held = Inventory[_selected];
        ItemDef? heldDef = held.IsEmpty ? null : Content.Item(held.Item);
        int damage = heldDef is not null && heldDef.AttackDamage > 0 ? heldDef.AttackDamage : 1;
        Double3 eye = _player.Eye;
        if (TryHitMob(eye, _player.LookDirection, MeleeReach, damage, 0.5))
        {
            _attackCooldown = AttackCooldownSeconds;
            _digActive = false;
            _digProgress = 0;
            PushSound(GameSound.Swing, eye);
            return;
        }

        TargetInfo t = Target;
        if (!t.Valid || !_world.CanEdit(t.Cell)) { _digActive = false; _digProgress = 0; return; }
        BlockDef def = Content.Block(_materials.KindOf(World.Voxels.Cell(t.Cell).Material));
        if (def.Hardness < 0) { _digActive = false; _digProgress = 0; return; }
        if (!_digActive || _digCell != t.Cell)
        {
            _digActive = true;
            _digCell = t.Cell;
            _digProgress = 0;
            _digSoundTimer = 0;
        }
        ItemDef? tool = HeldTool();
        _digProgress += dt / MiningRules.BreakSeconds(def, tool);
        _digSoundTimer -= dt;
        if (_digSoundTimer <= 0)
        {
            _digSoundTimer = DigSoundInterval;
            PushSound(def.DigSound, CenterOf(t.Cell));
        }
        if (_digProgress >= 1.0)
        {
            _digActive = false;
            _digProgress = 0;
            BreakBlock(t.Cell, def, tool);
        }
    }

    private static Double3 CenterOf(Int3 c) => new(c.X + 0.5, c.Y + 0.5, c.Z + 0.5);

    private void BreakBlock(Int3 cell, BlockDef def, ItemDef? tool)
    {
        World.Voxels.Excavate(cell);
        Double3 centre = CenterOf(cell);
        if (def.Kind == BlockKind.Furnace) Furnaces.Remove(cell, FurnaceDropSink);
        if (_openStation is not null && _openStationCell == cell) CloseStation();
        if (MiningRules.CanHarvest(def, tool) && !def.Drop.IsNone)
        {
            int count = MiningRules.RollDropCount(def, _seed, cell);
            if (count > 0) SpawnDrop(new ItemStack(def.Drop, count, -1), centre, new Double3(0, 2.0, 0));
        }
        if (tool is not null && Inventory.DamageTool(_selected, 1))
        {
            ShowToast("Your tool broke", 2);
            PushSound(GameSound.Click, centre);
        }
        PushSound(def.BreakSound, centre);
        if (def.Kind == BlockKind.EmberHeart && !_hasWon)
        {
            _hasWon = true;
            _phase = GamePhase.Won;
            Events.Push(new GameEvent(GameEventKind.Won, GameSound.Win, _player.Feet, 0, 0, null));
            ShowToast("The Ember Heart is yours!", 1);
        }
    }

    private void FurnaceDropSink(in ItemStack stack, Int3 cell) =>
        SpawnDrop(stack, CenterOf(cell), new Double3(0, 2.0, 0));

    private void UseTarget()
    {
        TargetInfo t = Target;
        if (t.Valid)
        {
            BlockKind kind = _materials.KindOf(World.Voxels.Cell(t.Cell).Material);
            if (kind == BlockKind.Furnace && !Furnaces.TryOpen(t.Cell))
            {
                ShowToast("Too many furnaces", 2);
                return;
            }
            if (kind == BlockKind.Workbench || kind == BlockKind.Furnace)
            {
                CraftStation st = kind == BlockKind.Workbench ? CraftStation.Workbench : CraftStation.Furnace;
                CloseStation();
                _openStation = st;
                _openStationCell = t.Cell;
                Events.Push(new GameEvent(GameEventKind.StationOpened, GameSound.Click, CenterOf(t.Cell), (int)st, 0, null));
                return;
            }
        }
        ItemStack held = Inventory[_selected];
        if (held.IsEmpty) return;
        ItemDef def = Content.Item(held.Item);
        if (def.Kind == ItemKind.Food)
        {
            if (SurvivalRules.Eat(ref _vitals, def))
            {
                Inventory.Set(_selected, held.Count > 1 ? held with { Count = held.Count - 1 } : default);
                PushSound(GameSound.Eat, _player.Eye);
            }
            return;
        }
        if (def.Places != BlockKind.Air) TryPlaceHeld(t);
    }

    private bool TryPlaceHeld(TargetInfo t)
    {
        if (!t.Valid || _phase == GamePhase.Dead) return false;
        ItemStack held = Inventory[_selected];
        if (held.IsEmpty) return false;
        ItemDef item = Content.Item(held.Item);
        if (item.Places == BlockKind.Air) return false;
        var cell = new Int3(t.Cell.X + t.Normal.X, t.Cell.Y + t.Normal.Y, t.Cell.Z + t.Normal.Z);
        if (!_world.CanEdit(cell)) return false;
        CellInfo existing = World.Voxels.Cell(cell);
        BlockKind there = existing.Material.IsAir ? BlockKind.Air : _materials.KindOf(existing.Material);
        if (there != BlockKind.Air && there != BlockKind.Water) return false;
        BlockDef def = Content.Block(item.Places);
        if ((def.Flags & MaterialFlags.Solid) != MaterialFlags.None && (Aabb.Cell(cell).Intersects(_player.Body) || _mobs.OverlapsCell(cell))) return false;
        World.Voxels.SetBlock(cell, _materials.BlockState(item.Places));
        Inventory.Set(_selected, held.Count > 1 ? held with { Count = held.Count - 1 } : default);
        PushSound(GameSound.Place, CenterOf(cell));
        return true;
    }
}

using System;
using System.IO;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Mathematics;
using RedStrata.Gameplay;
using RedStrata.Hosting;
using RedStrata.Lighting;
using RedStrata.Physics.Character;
using RedStrata.Storage;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace Delve.Game;

/// <summary>Singleplayer Strata Delve: owns the hosted world, the player and the rules.</summary>
public sealed partial class DelveGame : IDisposable
{
    /// <summary>Fixed simulation step in seconds.</summary>
    public const double Step = 1.0 / 60.0;
    /// <summary>Dig/place reach in metres.</summary>
    public const double Reach = 6.0;
    /// <summary>Crystals needed to win (legacy; the game is won by mining the Ember Heart).</summary>
    public const int CrystalGoal = 12;
    /// <summary>Number of hotbar slots.</summary>
    public const int SlotCount = Inventory.HotbarSize;
    /// <summary>Maximum items per slot (default stack size).</summary>
    public const int MaxStack = 64;
    private const double WalkSpeed = 4.3;
    private const double SprintSpeed = 6.5;
    private const double SneakSpeed = 1.8;
    private const double FluidSpeedFactor = 0.6;
    private const double MaxFrameTime = 0.25;
    private const int MaxTicksPerFrame = 5;
    private const ulong PlayerId = 1;
    private const double StationRange = 5.0;

    private static readonly PlayerSettings Body = new() { Gravity = 9.8, JumpSpeed = 5, MaxSpeed = SprintSpeed, SwimSpeed = SprintSpeed * FluidSpeedFactor };

    /// <summary>Too short to fall noticeably: the step only lifts the body.</summary>
    private const double LiftSeconds = 1e-6;

    private readonly GameWorld _world;
    private readonly BodyMover _lift;
    private readonly DelveMaterials _materials;
    private readonly ulong _seed;
    private readonly Logger _log;
    private Player _player = null!; // LoadOrSpawn puts it somewhere before Open returns
    private PlayerVitals _vitals = PlayerVitals.Fresh();
    private int _selected;
    private double _accumulator;
    private long _tick;
    private Double3 _spawn;
    private GamePhase _phase = GamePhase.Playing;
    private bool _hasWon;
    private bool _prevUse;
    private bool _disposed;
    private double _hurtFlash;
    private bool _headInWater;
    private bool _inLava;
    private bool _inFluid;
    private readonly SlotStack[] _viewSlots = new SlotStack[SlotCount];

    private DelveGame(GameWorld world, DelveMaterials materials, DelveContent content, ulong seed, Logger log)
    {
        _world = world;
        _lift = world.CreateMover(new BodySettings(Body.Width / 2, Body.Height));
        _materials = materials;
        _seed = seed;
        _log = log;
        Content = content;
        Inventory = new Inventory(content);
        Furnaces = new FurnaceSystem(content);
        Events = new GameEventQueue();
        InitMobs();
        Columns.Radius = DelveSettings.DefaultRenderDistance;
    }

    /// <summary>Hosted world (voxels, simulation, entities).</summary>
    public HostedWorld World => _world.Hosted;
    /// <summary>
    /// Terrain and light around the player. Its radius is the render distance. The game asks for them in every tick; while it is paused, the view
    /// goes on.
    /// </summary>
    public ColumnStreamer Columns => _world.Columns;
    /// <summary>Material set used by this game.</summary>
    public DelveMaterials Materials => _materials;
    /// <summary>Block, item and tool tables.</summary>
    public DelveContent Content { get; }
    /// <summary>Player inventory (9 hotbar slots then 27 backpack slots).</summary>
    public Inventory Inventory { get; }
    /// <summary>Gameplay events (sounds, toasts, damage) for the client to drain.</summary>
    public GameEventQueue Events { get; }
    /// <summary>Furnace state of the world.</summary>
    public FurnaceSystem Furnaces { get; }
    /// <summary>World clock.</summary>
    public GameClock Clock => new(_tick);
    /// <summary>Current phase.</summary>
    public GamePhase Phase => _phase;
    /// <summary>True once the Ember Heart has been mined in this session or save.</summary>
    public bool HasWon => _hasWon;
    /// <summary>Player vitals (settable for tools and tests).</summary>
    public PlayerVitals Vitals { get => _vitals; set => _vitals = value; }

    /// <summary>Opens or creates the game world in <paramref name="saveDir"/>.</summary>
    /// <param name="saveDir">Save directory.</param>
    /// <param name="seed">World seed.</param>
    /// <param name="logger">Null: no log.</param>
    /// <param name="workerThreads">As in <see cref="GameWorldOptions.WorkerThreads"/>.</param>
    /// <exception cref="WorldOpenException">
    /// The save is in use, damaged, incompatible or unavailable. A player record that cannot be read now, or cannot be kept, makes it unavailable.
    /// </exception>
    public static DelveGame Open(string saveDir, ulong seed, Logger? logger = null, int workerThreads = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(saveDir);
        var registry = new MaterialRegistry();
        DelveContent content = DelveContent.Create();
        var materials = new DelveMaterials(registry, content);
        var world = GameWorld.Open(new GameWorldOptions(saveDir, seed, registry, new DelveGenerator())
        {
            Layout = WorldLayout.Standard,
            ViewRadius = DelveSettings.MaxRenderDistance,
            Light = (in CellInfo cell) => LightOf(content, materials, in cell),
            WorkerThreads = workerThreads,
            Logger = logger,
        });
        try
        {
            var game = new DelveGame(world, materials, content, seed, logger ?? Logger.None);
            game.LoadOrSpawn(saveDir);
            world.Saving += game.StagePlayer; // Not earlier: a save must not replace a record that could not be read.
            return game;
        }
        catch
        {
            world.Dispose();
            throw;
        }
    }

    /// <summary>Advances the game by <paramref name="dt"/> seconds using fixed 60 Hz steps (at most 5 per call).</summary>
    public void Update(double dt, in PlayerInput input)
    {
        ThrowIfDisposed();
        if (double.IsNaN(dt) || dt <= 0) return;
        _accumulator += Math.Min(dt, MaxFrameTime);
        _player.Yaw = input.Yaw;
        _player.Pitch = input.Pitch;
        int ticks = 0;
        while (_accumulator >= Step && ticks < MaxTicksPerFrame)
        {
            _accumulator -= Step;
            SimulateTick(input);
            ticks++;
        }
        if (_accumulator >= Step) _accumulator = 0;
        bool usePressed = input.Use && !_prevUse;
        _prevUse = input.Use;
        if (usePressed && _phase != GamePhase.Dead) UseTarget();
    }

    private void SimulateTick(in PlayerInput input)
    {
        _tick++;
        _hurtFlash = Math.Max(0, _hurtFlash - Step * 3.0);
        if (_phase != GamePhase.Dead)
        {
            MoveOnce(input);
            StepVitals(input);
            StepInteract(input, Step);
            CheckStationRange();
        }
        Furnaces.Step(1, Events);
        StepMobs();
        StepDrops();
        _world.Step(_player.Feet);
    }

    /// <summary>Snapshot of the player state.</summary>
    public PlayerView Player
    {
        get
        {
            for (int i = 0; i < SlotCount; i++)
            {
                ItemStack s = Inventory[i];
                MaterialId mat = MaterialId.Air;
                if (!s.IsEmpty)
                {
                    BlockKind k = Content.Item(s.Item).Places;
                    if (k != BlockKind.Air) mat = _materials.Material(k);
                }
                _viewSlots[i] = new SlotStack(mat, mat.IsAir ? 0 : s.Count);
            }
            int crystals = Inventory.CountOf(new ItemId(DelveItems.EmberCrystal));
            return new PlayerView(_player.Eye, _player.Feet, _player.Yaw, _player.Pitch, _player.OnGround, _inFluid,
                crystals, CrystalGoal, _viewSlots, _selected, _hasWon,
                _vitals.Health, SurvivalRules.MaxHealth, _vitals.Hunger, SurvivalRules.MaxHunger, _vitals.Air,
                _headInWater, _inLava, _phase, DigProgress, _hurtFlash);
        }
    }

    /// <summary>
    /// Saves the player and the world in one commit and waits for it. The world also does that by itself once a minute of play. Storage errors
    /// are reported, not thrown.
    /// </summary>
    public SaveReport Save()
    {
        ThrowIfDisposed();
        return _world.Save();
    }

    /// <summary>Outcome of the last save that ended, also of an autosave. A failed save is tried again by the next one.</summary>
    public SaveReport LastSave => _world.LastSave;

    /// <summary>Saves and releases the world.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        SaveReport saved = Save();
        if (!saved.Ok) _log.Error("The game was not saved completely: " + saved.Error);
        _disposed = true;
        _world.Dispose();
    }

    private static LightProps LightOf(DelveContent content, DelveMaterials materials, in CellInfo cell)
    {
        if (cell.Material.IsAir)
        {
            return cell.Fluid.IsAir ? new LightProps(0, 0) : new LightProps(0, 2);
        }

        BlockDef def = content.Block(materials.KindOf(cell.Material));
        return new LightProps(def.LightEmission, def.LightOpacity);
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(DelveGame));
    }

    private void ShowToast(string text, int level)
    {
        Events.Push(new GameEvent(GameEventKind.Toast, GameSound.None, _player.Feet, level, 0, text));
    }

    private void PushSound(GameSound sound, Double3 pos)
    {
        if (sound == GameSound.None) return;
        Events.Push(new GameEvent(GameEventKind.Sound, sound, pos, 0, 0, null));
    }
}

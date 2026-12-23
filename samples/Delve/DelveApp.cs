using System;
using System.IO;
using Delve.Assets;
using Delve.Game;
using Delve.Render;
using RedStrata.App;
using RedStrata.Assets;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Gameplay;
using RedStrata.Platform;
using RedStrata.Render.GL;
using RedStrata.UI;
using RedStrata.View;

namespace Delve;

/// <summary>Strata Delve: loads the assets, opens worlds from the menus and connects the game rules with input, view, UI and sound.</summary>
public sealed partial class DelveApp : GameApp
{
    private const int MaxMobs = 64;
    private const int MaxDrops = 256;

    /// <summary>Where the build puts the cooked pak, as a path in <see cref="GamePlatform.Assets"/>.</summary>
    private const string PakAsset = "content/delve.rspak";

    private readonly DelveOptions _options;
    private readonly GamePlatform _platform;
    private readonly string _savesRoot;
    private readonly SaveCatalog _catalog;
    private readonly string _settingsPath;
    private readonly AutoplayScript? _autoplay;
    private readonly InputAction _forward, _back, _left, _right, _jump, _sprint, _sneak, _attack, _use;
    private readonly InputAction _menuKey, _inventoryKey, _debugKey, _screenshotKey;
    private readonly InputAction[] _slotKeys = new InputAction[DelveGame.SlotCount];
    private readonly ScreenStack _stack = new();
    private readonly MobView[] _mobs = new MobView[MaxMobs];
    private readonly DropView[] _drops = new DropView[MaxDrops];

    // Set by OnLoad.
    private EntityRenderer _entities = null!;
    private SkyRenderer _sky = null!;
    private GlTextureArray _atlas = null!;
    private GameAudio _audio = null!;
    private UiContext _ui = null!;
    private HudOverlay _overlay = null!;
    private DelveSettings _settings = new();

    // Set while a world is open.
    private DelveGame? _game;
    private WorldView? _view;
    private BlockAppearance? _appearance;
    private EntityDrawer? _entityDrawer;
    private string _gameDir = string.Empty;
    private SavedWorld? _savedWorld;

    private double _yaw;
    private double _pitch;
    private double _fps;
    private double _fpsTime;
    private int _fpsFrames;
    private bool _showDebug;
    private string? _status;
    private RenderStats _lastStats;

    /// <summary>Creates the app from validated command-line options. Start it with <see cref="Run()"/>.</summary>
    public DelveApp(DelveOptions options, GamePlatform platform)
        : base(new GameSettings
        {
            Title = "Strata Delve",
            Width = options.Width,
            Height = options.Height,
            StepsPerSecond = 0, // DelveGame has its own steps
            EscapeQuits = false,
            SaveDirectory = options.SavesRoot,
            LogDirectory = Path.Combine(options.SavesRoot, "logs"),
        })
    {
        _options = options;
        _platform = platform;
        _savesRoot = Path.GetFullPath(platform.DataPath(options.SavesRoot));
        _settingsPath = Path.Combine(_savesRoot, "settings.json");
        _catalog = new SaveCatalog(_savesRoot, "delve-world.txt", log: Log);
        _autoplay = options.Autoplay ? new AutoplayScript() : null;
        _forward = Input.Bind(Key.W);
        _back = Input.Bind(Key.S);
        _left = Input.Bind(Key.A);
        _right = Input.Bind(Key.D);
        _jump = Input.Bind(Key.Space);
        _sprint = Input.Bind(Key.LeftControl);
        _sneak = Input.Bind(Key.LeftShift);
        _attack = Input.Bind(MouseButton.Left);
        _use = Input.Bind(MouseButton.Right);

        // These also work while the mouse is free, for example after a focus loss.
        _menuKey = Input.BindAlways(Key.Escape);
        _inventoryKey = Input.BindAlways(Key.E);
        _debugKey = Input.BindAlways(Key.F3);
        _screenshotKey = Input.BindAlways(Key.F2);
        for (int i = 0; i < _slotKeys.Length; i++)
        {
            _slotKeys[i] = Input.BindAlways(Key.D1 + i);
        }
    }

    /// <summary>Runs the game to its end. Returns 0 for success and 1 for a failure.</summary>
    public int Run() => Run(_platform, new LaunchOptions
    {
        SaveDirectory = _options.SavesRoot,
        Seconds = _options.Seconds,
        Show = _options.Show,
        ScreenshotPath = _options.Screenshot,
    });

    protected override void OnLoad()
    {
        Directory.CreateDirectory(_savesRoot);
        DelveAssets assets;
        try
        {
            assets = _options.PakPath is { } file ? DelveAssets.Load(file) : DelveAssets.Load(PakAsset, Platform.Assets);
        }
        catch (Exception ex) when (ex is WireFormatException or IOException or UnauthorizedAccessException)
        {
            Log.Warn("Could not load asset pak '" + (_options.PakPath ?? PakAsset) + "' (" + ex.Message + "); using built-in assets.");
            assets = DelveAssets.Generate();
        }

        TextureData atlas = assets.Atlas;
        _atlas = Own(GlTextureArray.Create(Gl, atlas.Width, atlas.Height, atlas.Layers, atlas.MipCount, atlas.Pixels));
        Renderer.SetTextures(_atlas);
        Hud.SetSprites(_atlas);
        Hud.SetFont(null); // the built-in pixel font
        _entities = Own(new EntityRenderer(Gl));
        _sky = Own(new SkyRenderer(Gl));
        _audio = Own(new GameAudio(assets, _options.Mute || Unattended ? null : Platform.CreateAudio, Log));
        DelveContent content = DelveContent.Create();
        _ui = new UiContext(Hud, DelveUi.CreateTheme(), clipboard: Platform.Clipboard);
        SetUpTouch();
        _overlay = new HudOverlay(content);
        _settings = DelveSettings.Load(_settingsPath);
        if (_settings.FileUnusable) Log.Warn("Could not read '" + _settingsPath + "'; using default settings. The next change keeps the old file as '.bad'.");
        ApplyToRuntime();

        if (_options.DirectPlay)
        {
            StartDirectly();
        }
        else
        {
            ShowMainMenu();
        }

        Input.MenuOpen = _stack.IsOpen; // before the first frame, which captures the mouse otherwise
    }

    protected override void OnExit()
    {
        double fps = Elapsed > 0 ? FrameCount / Elapsed : 0;
        Console.WriteLine($"delve: frames={FrameCount} avg_fps={fps:F1} elapsed={Elapsed:F2}s sections={_lastStats.Sections} quads={_lastStats.Quads} resident={_lastStats.ResidentSections} meshed={_view?.ResidentCount ?? 0} eye={_game?.Player.Eye}");
        CloseGame();
    }

    private SavedWorld FindOrCreate(string name, ulong seed)
    {
        foreach (SavedWorld world in _catalog.List())
        {
            if (world.Name == name && world.Seed == seed) return world;
        }

        return _catalog.Create(name, seed);
    }

    /// <summary>Opens the world and the screen that the command line asks for.</summary>
    private void StartDirectly()
    {
        SavedWorld? world = _options.SaveDir == null ? FindOrCreate(_options.WorldName ?? "Delve", _options.Seed) : null;
        string dir = world?.Directory ?? Platform.DataPath(_options.SaveDir!);
        OpenGame(dir, _options.Seed, world);
        if (_game == null)
        {
            Fail("The world '" + dir + "' did not open.");
            ShowMainMenu();
            return;
        }

        if (_options.StartAt == "heart")
        {
            Int3 heart = DelveGenerator.EmberHeartPosition(_options.Seed);
            _game.Teleport(new Double3(heart.X + 0.5, heart.Y + 1, heart.Z + 0.5));
            _pitch = -0.45; // stand on the heart and look across the chamber
        }

        switch (_options.StartScreen)
        {
            case "pause":
                _stack.Push(new PauseScreen(this, _stack));
                break;
            case "settings":
                _stack.Push(new SettingsScreen(this, _stack));
                break;
            case "inventory":
                _stack.Push(new InventoryScreen(_game, _stack));
                break;
        }
    }
}

using System;
using System.Globalization;
using RedStrata.App;
using RedStrata.Core.Mathematics;
using RedStrata.Gameplay;
using RedStrata.Platform;
using RedStrata.Render.GL;
using RedStrata.UI;
using RedStrata.View;
using RedStrata.World;
using RedStrata.World.Voxels;

/// <summary>
/// The smallest voxel game: walk, dig and build, with keyboard and mouse or on a touch screen. The base class owns the window and calls the
/// methods below. Program.cs starts it on Windows.
/// </summary>
internal sealed class HelloGame : GameApp
{
    private const double WalkSpeed = 4.3, RunSpeed = 7, Reach = 6;
    private const int ViewRadius = 6;
    private GameWorld _world = null!;
    private WorldView _view = null!;
    private Player _player = null!;
    private UiContext _ui = null!;
    private MaterialId _brick;
    private bool _paused;
    private readonly InputAction _ahead, _back, _left, _right, _run, _jump, _dig, _build, _menu;

    public HelloGame()
        : base(new GameSettings { Title = "HelloVoxel", EscapeQuits = false })
    {
        _ahead = Input.Bind(Key.W);
        _back = Input.Bind(Key.S);
        _left = Input.Bind(Key.A);
        _right = Input.Bind(Key.D);
        _run = Input.Bind(Key.LeftShift);
        _jump = Input.Bind(Key.Space);
        _dig = Input.Bind(MouseButton.Left);
        _build = Input.Bind(MouseButton.Right);
        _menu = Input.BindAlways(Key.Escape);
    }

    // Once, when the window is ready. What is passed to Own is disposed at the end.
    protected override void OnLoad()
    {
        var blocks = new BlockSet();
        var hills = new Hills(blocks);
        _brick = blocks.Add("hello:brick", 0xB84D38);
        _world = Own(GameWorld.Open(new GameWorldOptions(Launch.SaveDirectory, 1, blocks.Registry, hills)
        {
            Layout = new WorldLayout(-32, 64),
            ViewRadius = ViewRadius,
            WorkerThreads = Platform.WorkerThreads,
            Logger = Log,
        }));
        _view = Own(new WorldView(Renderer, _world.Columns, BlockLooks.FromColors(blocks.Registry, blocks.Colors),
            new WorldViewOptions { Logger = Log }));
        _player = new Player(_world, _world.FindSpawn(0, 0)) { Pitch = Unattended ? -0.3 : 0 };
        _ui = new UiContext(Hud);
        Governor = new ViewGovernor(minRadius: 3, maxRadius: ViewRadius, frameRate: 60); // Sees less far on a phone that is too slow or hot.

        // Touch screens also have jump, menu, tap to build and hold to dig without being asked. They press the same keys.
        Input.Touch.SetStick(Key.W, Key.S, Key.A, Key.D, sprint: Key.LeftShift);
    }

    // Every frame: looking, clicks, and loading what comes into view.
    protected override void OnFrame(double dt)
    {
        _ui.BeginFrame(Window, dt, attended: !Unattended);
        if (_menu.Pressed) Pause(!_paused);
        _player.Look(Input.LookX, Input.LookY);
        if (_dig.Pressed) _world.TryDig(Target(), out _);
        if (_build.Pressed) _world.TryBuild(Target(), _brick, _player.Body);
        _world.Columns.Radius = Governor!.Radius;
        _view.Update(_player.Eye);
    }

    // 60 times per second, whatever the frame rate is: movement and simulation.
    protected override void OnStep(double dt)
    {
        if (_paused) return;

        // A run with --seconds has no player: it walks ahead and hops over ledges.
        MoveInput move = Unattended
            ? new MoveInput(1, 0, _player.Yaw, true)
            : new MoveInput(Input.AxisValue(_ahead, _back), Input.AxisValue(_right, _left), _player.Yaw, _jump.Held);
        _player.Step(move, _run.Held ? RunSpeed : WalkSpeed, dt);
        _world.Step(_player.Feet);
    }

    protected override void OnDraw()
    {
        var camera = new Camera(_player.EyeAt(StepAlpha), _player.Yaw, _player.Pitch, 1.22, Window.Width, Window.Height);
        float far = _world.Columns.Radius * 16;
        Renderer.Render(camera, new RenderEnvironment(0.55f, 0.72f, 0.95f, FogStart: far * 0.625f, FogEnd: far, Daylight: 1));
        RaycastHit hit = Target();
        if (hit.Hit) Renderer.DrawBlockOutline(camera, hit.Cell.X, hit.Cell.Y, hit.Cell.Z);

        Hud.Begin(Window.Width, Window.Height);
        _ui.Text(_ui.Touch
            ? "Left side: walk  Tap: build  Hold: dig"
            : "WASD move  Shift run  Space jump  LMB dig  RMB build  Esc menu", 12, 12);
        Hud.DrawCrosshair();
        Input.Touch.Draw(Hud);
        if (_paused) DrawMenu();
        _ui.EndFrame();
        Hud.End();
    }

    // The system may end the game while it is in the background.
    protected override void OnSuspend()
    {
        Save();
        Pause(true);
    }

    protected override void OnExit()
    {
        Save();
        Double3 p = _player.Feet;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"frames={FrameCount} fps={FrameCount / Math.Max(Elapsed, 0.001):F1} sections={_view.ResidentCount} position={p.X:F2},{p.Y:F2},{p.Z:F2}"));
    }

    private void DrawMenu()
    {
        const float w = 280, h = 64;
        float x = (_ui.Width - w) / 2, y = (_ui.Height / 2) - h - 8;
        _ui.Shade();
        if (_ui.Button("continue", "Continue", x, y, w, h, primary: true)) Pause(false);
        if (_ui.Button("quit", "Save and quit", x, y + h + 16, w, h)) Quit();
    }

    private void Pause(bool paused)
    {
        _paused = paused;
        Input.MenuOpen = paused; // Frees the mouse and hides the touch controls.
    }

    private void Save()
    {
        SaveReport save = _world.Save();
        if (!save.Ok) Fail(save.Error!);
    }

    private RaycastHit Target() => _world.Raycast(_player.Eye, _player.LookDirection, Reach);
}

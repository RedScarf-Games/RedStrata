using System;
using RedStrata.App;
using RedStrata.Assets;
using RedStrata.Core.Mathematics;
using RedStrata.Gameplay;
using RedStrata.Platform;
using RedStrata.Render.GL;
using RedStrata.UI;
using RedStrata.View;
using RedStrata.World.Voxels;

namespace Terraces;

/// <summary>
/// A small land-shaping and building game without a player body: a camera over the land, and a pointer that digs, builds and makes roads. It is
/// played with mouse and keyboard or with the fingers. The rules are in <see cref="Terraces.Village"/>, the land is in <see cref="Land"/>. With
/// <c>--join</c> it shows the village of a server.
/// </summary>
public partial class TerracesApp : GameApp
{
    private const int ViewRadius = 8;
    private static readonly LaunchOption SmoothOption = new("--smooth", null, "The ground has slopes instead of steps. A server must have the same.");
    private GameWorld? _world; // Null on a server.
    private IVillage _village = null!;
    private WorldView _view = null!;
    private FarTerrain _far = null!;
    private GroundLook _ground = null!;
    private VillageLook _objects = null!;
    private WaterLook _water = null!;
    private UiContext _ui = null!;
    private readonly OrbitCamera _camera = new() { Distance = 45, Yaw = 0.6 };
    private bool _paused, _smooth, _reshape;
    private readonly InputAction _ahead, _back, _left, _right, _turnLeft, _turnRight, _smaller, _larger, _turn, _undo, _parallel, _menu;
    private readonly InputAction[] _tools;

    public TerracesApp()
        : base(new GameSettings
        {
            Title = "Terraces",
            EscapeQuits = false,
            StepsPerSecond = Land.StepsPerSecond,
            Options = [SmoothOption, JoinOption, NameOption],
        })
    {
        Input.CaptureMouse = false;
        Input.BindPan(MouseButton.Middle); // The left button and one finger belong to the tool.
        Input.Touch.UsePointerLayout();
        _ahead = Input.Bind(Key.W, Key.Up);
        _back = Input.Bind(Key.S, Key.Down);
        _left = Input.Bind(Key.A, Key.Left);
        _right = Input.Bind(Key.D, Key.Right);
        _turnLeft = Input.Bind(Key.Q);
        _turnRight = Input.Bind(Key.E);
        _tools = [Input.Bind(Key.D1), Input.Bind(Key.D2), Input.Bind(Key.D3), Input.Bind(Key.D4), Input.Bind(Key.D5), Input.Bind(Key.D6)]; // As in Tool.
        _smaller = Input.Bind(Key.Minus);
        _larger = Input.Bind(Key.Equals);
        _turn = Input.Bind(Key.R);
        _undo = Input.Bind(Key.Z);
        _parallel = Input.Bind(Key.V);
        _menu = Input.BindAlways(Key.Escape);
        _camera.LimitDistance(10, 90);
        _camera.LimitPitch(-Math.PI / 2, -0.25);
    }

    // For programs that check or measure the game from outside. The first two are for the own land.
    public GameWorld World => _world!;
    public Village Village => (Village)_village;
    public WorldView View => _view;
    public FarTerrain Far => _far;
    public OrbitCamera Camera => _camera;

    protected override void OnLoad()
    {
        _ui = new UiContext(Hud);
        Governor = new ViewGovernor(minRadius: 4, maxRadius: ViewRadius, frameRate: 60);
        _smooth = Launch.Has(SmoothOption);
        _camera.GroundHeight = (x, z) => Heights.At(_village.Voxels, x, z);
    }

    // It is asked every frame until it is true. A server needs some time to send the land.
    protected override bool OnLoading(double dt)
    {
        if (Launch.ValueOf(JoinOption) is { } address)
        {
            if (!Join(address)) return false;
            Show(_remote!);
        }
        else
        {
            Show(OpenOwn());
        }

        _camera.Snap();
        return true;
    }

    private Village OpenOwn()
    {
        string directory = Unattended ? Launch.SaveDirectory + "-demo" : Launch.SaveDirectory; // The demo leaves the player's land alone.
        using AssetPack pack = OpenPack();
        _world = Own(Land.Open(directory, out Land land, ViewRadius, Platform.WorkerThreads, Log, _smooth));
        var village = new Village(_world, land, pack);
        _world.LoadArea(_camera.Focus);
        return village;
    }

    private AssetPack OpenPack() => AssetPack.Open(Terraces.Village.PackPath, Platform.Assets);

    /// <summary>Makes all that draws a village.</summary>
    private void Show(IVillage village)
    {
        _village = village;
        using AssetPack pack = OpenPack();
        BlockLooks looks = BlockLooks.FromColors(village.Voxels.Materials, village.Land.Colors);
        _ground = Own(new GroundLook(Gl, looks));
        Renderer.SurfaceMaterial = _ground.Material;
        _view = Own(new WorldView(Renderer, village.Columns, looks, new WorldViewOptions { Logger = Log }));
        _far = Own(new FarTerrain(Gl, _view, village.Voxels.Field, _ground.Material, new FarTerrainOptions { Logger = Log }));
        _objects = Own(new VillageLook(Gl, village, pack));
        _water = Own(new WaterLook(Gl, village.Voxels, village.Land.Water, pack));
    }

    /// <summary>Opens the same land again with slopes instead of steps, or the other way round. What can be undone is lost.</summary>
    private void Reshape()
    {
        _reshape = false;
        _village.End();
        if (!Save()) return;
        foreach (IDisposable item in (ReadOnlySpan<IDisposable>)[_water, _objects, _far, _view, _ground, _world!]) Release(item);
        _smooth = !_smooth;
        Show(OpenOwn());
    }

    protected override void OnFrame(double dt)
    {
        if (_reshape) Reshape();
        _ui.BeginFrame(Window, dt, attended: !Unattended);
        _remote?.Update(_camera.Focus);
        if (_menu.Pressed) Pause(!_paused);
        for (int i = 0; i < _tools.Length; i++)
        {
            if (_tools[i].Pressed) Choose((Tool)i);
        }

        if (_smaller.Pressed) Resize(-1);
        if (_larger.Pressed) Resize(1);
        if (_turn.Pressed) _turns = (_turns + 1) % 4;
        if (_undo.Pressed) _village.Undo();
        if (_parallel.Pressed) SwitchView();

        MoveCamera(dt);
        HideTool();
        if (Unattended) ShowDemo();
        else UseTool();
        _village.Columns.Radius = Governor!.Radius;
        _view.Update(_camera.Focus);
        _far.Update(_camera.Focus);
        _water.Update(_camera.Focus, _village.Columns.Radius);
        _ground.ShowRoads(_village.Land.Roads, _camera.Focus, _village.Columns.Radius * 16);
    }

    // The land near the point that the camera looks at stays loaded. The eye may be far away from it.
    protected override void OnStep(double dt) => _world?.Step(_camera.Focus);

    protected override void OnDraw()
    {
        Camera camera = _camera.ToCamera(Window.Width, Window.Height);
        if (_camera.Orthographic) camera = camera with { Far = _far.FarDistance(camera.Eye) };

        // The hills go on to the horizon, and the fog hides where they end.
        var environment = new RenderEnvironment(0.70f, 0.80f, 0.90f, FogStart: 1200, FogEnd: 4000, Daylight: 1) { FogFromFocus = true };
        Renderer.BeginFrame(camera, environment);
        _far.Draw(camera, environment);
        _objects.Draw(camera, environment, _camera.Focus, _village.Columns.Radius * 24);
        _water.DrawSources(camera, environment);
        Renderer.Render(camera, environment, clear: false);
        _objects.DrawOutline(camera, _brush);
        _water.Draw(camera, environment, Elapsed); // Last, because it is transparent.

        Hud.Begin(Window.Width, Window.Height);
        DrawHud();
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
        Console.WriteLine($"frames={FrameCount} fps={FrameCount / Math.Max(Elapsed, 0.001):F1} sections={_view.ResidentCount} complete={_view.IsComplete}");
    }

    private void MoveCamera(double dt)
    {
        double step = _camera.Distance * 0.8 * dt;
        _camera.Move(InputMap.Axis(_right, _left) * step, InputMap.Axis(_ahead, _back) * step);
        _camera.Yaw += InputMap.Axis(_turnRight, _turnLeft) * 1.5 * dt;
        _camera.Control(Input, Window.Width, Window.Height);
        _camera.Update(dt);
    }

    private void SwitchView() => _camera.Orthographic = !_camera.Orthographic;

    private void Pause(bool paused)
    {
        _paused = paused;
        Input.MenuOpen = paused;
    }

    private bool Save()
    {
        if (_world?.Save() is not { Ok: false } save) return true;
        Fail(save.Error!);
        return false;
    }
}

#if RS_MEASURE
using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using RedStrata.App;
using RedStrata.Core.Mathematics;
using RedStrata.Gameplay;
using RedStrata.Platform;
using RedStrata.Render.GL;
using RedStrata.View;
using RedStrata.World;
using RedStrata.World.Voxels;
using RedStrata.World.Generation;

namespace Terraces.Android;

/// <summary>
/// The second device check, without the game: compiles every built-in surface material and the one of the game, then measures 2,000 meshes of
/// 1,000 triangles with the opaque and with the cutout model material, then far terrain of 4 km around the land of the game.
/// </summary>
internal sealed class LoadCheckApp : GameApp
{
    public const string Argument = "--selfcheck-load";

    private const int Instances = 2000;
    private const int Columns = 50;
    private const double WarmupSeconds = 3;
    private const double MeasureSeconds = 10;
    private const double FarSeconds = 30;
    private const double FarTimeoutSeconds = 180;
    private const int TextureSide = 64;

    private readonly string _directory;
    private readonly MeshInstance[] _instances = new MeshInstance[Instances];
    private readonly FrameTimes _frames = new();
    private readonly FrameTimes _update = new();
    private readonly FrameTimes _draw = new();
    private readonly OrbitCamera _camera = new() { Distance = 90, Yaw = 0.6 };
    private GameWorld _world = null!;
    private WorldView _view = null!;
    private GroundLook _look = null!;
    private GlTextureArray _solid = null!;
    private GlTextureArray _holes = null!;
    private MeshRenderer _meshes = null!;
    private StaticMesh _mesh = null!;
    private SurfaceMaterial? _opaque;
    private SurfaceMaterial? _cutout;
    private FarTerrain _far = null!;
    private Phase _phase;
    private long _began;
    private long _last;
    private int _drawn;
    private bool _ok = true;
    private int _setUpFrames; // Frames still left out of the far terrain times.
    private double _setUpMilliseconds; // Loading the area and making the far terrain.

    private LoadCheckApp(string directory)
        : base(new GameSettings { Title = "Terraces", EscapeQuits = false, StepsPerSecond = Terraces.Land.StepsPerSecond })
    {
        _directory = directory;
        Input.CaptureMouse = false;
    }

    private enum Phase
    {
        WarmOpaque,
        Opaque,
        WarmCutout,
        Cutout,
        FarBuild,
        FarMove,
        Done,
    }

    private double Seconds => Stopwatch.GetElapsedTime(_began).TotalSeconds;

    public static int Run(GamePlatform platform)
    {
        string directory = Path.Combine(platform.DataDirectory, "selfcheck-terraces-load");
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }

        var app = new LoadCheckApp(directory);
        int code = app.Run(platform, []);
        bool ok = app._ok && code == 0 && app._phase == Phase.Done;
        Console.WriteLine("selfcheck result: " + (ok ? "ok" : "DIFFERENT"));
        return ok ? 0 : 1;
    }

    protected override void OnLoad()
    {
        _world = Own(Terraces.Land.Open(_directory, out Land land, 8, Platform.WorkerThreads, Log));
        BlockLooks looks = BlockLooks.FromColors(_world.Voxels.Materials, land.Colors);
        _look = Own(new GroundLook(Gl, looks));
        Renderer.SurfaceMaterial = _look.Material;
        _view = Own(new WorldView(Renderer, _world.Columns, looks, new WorldViewOptions { Logger = Log }));

        _solid = Own(Checker(holes: false));
        _holes = Own(Checker(holes: true));
        Console.WriteLine("selfcheck materials: ground (the game's own) ok");
        Compile("textured", () => SurfaceMaterial.Textured(Gl, _solid));
        Compile("triplanar", () => SurfaceMaterial.Triplanar(Gl, _solid, 2));
        _opaque = Compile("model opaque", () => SurfaceMaterial.Model(Gl, _solid));
        _cutout = Compile("model cutoff", () => SurfaceMaterial.Model(Gl, _holes, alphaCutoff: 0.5));

        _meshes = Own(new MeshRenderer(Gl));
        _mesh = Own(Patch());
        for (int i = 0; i < Instances; i++)
        {
            double x = ((i % Columns) - (Columns / 2)) * 1.5;
            double z = ((i / Columns) - (Instances / Columns / 2)) * 1.5;
            _instances[i] = new MeshInstance(new Double3(x, 30, z), i * 0.37);
        }

        _camera.Focus = new Double3(0, 30, 0);
        _camera.Snap();
        _began = Stopwatch.GetTimestamp();
    }

    protected override void OnFrame(double dt)
    {
        long now = Stopwatch.GetTimestamp();
        double frame = _last == 0 ? 0 : Stopwatch.GetElapsedTime(_last, now).TotalMilliseconds;
        _last = now;
        if (_setUpFrames > 0)
        {
            _setUpFrames--;
            Console.WriteLine($"selfcheck far: set-up frame of {frame:F1} ms not counted");
            UpdateFar(dt, move: _phase == Phase.FarMove);
            if (_setUpFrames == 0)
            {
                _update.Clear();
                _draw.Clear();
            }

            return;
        }

        switch (_phase)
        {
            case Phase.WarmOpaque when Seconds > WarmupSeconds:
                Next(Phase.Opaque);
                break;
            case Phase.Opaque:
                _frames.Add(frame);
                if (Seconds > MeasureSeconds)
                {
                    ReportInstances("opaque");
                    Next(Phase.WarmCutout);
                }

                break;
            case Phase.WarmCutout when Seconds > WarmupSeconds:
                Next(Phase.Cutout);
                break;
            case Phase.Cutout:
                _frames.Add(frame);
                if (Seconds > MeasureSeconds)
                {
                    ReportInstances("cutout");
                    long start = Stopwatch.GetTimestamp();
                    StartFar();
                    _setUpMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    Console.WriteLine($"selfcheck far: loading the area and making the far terrain took {_setUpMilliseconds:F1} ms; "
                        + "this and the frames that compile and update for the first time are not counted");
                    Next(Phase.FarBuild);
                    _setUpFrames = 2; // The frame that holds StartFar and the first draw, then the first update.
                }

                break;
            case Phase.FarBuild:
                _frames.Add(frame);
                UpdateFar(dt, move: false);
                if (_far.IsComplete && _view.IsComplete && Seconds > 1)
                {
                    Console.WriteLine($"selfcheck far: radius 4096 m complete after {Seconds:F1} s, tiles={_far.TileCount} meshes={_far.MeshBytes >> 20} MB");
                    ReportFar("build");
                    Next(Phase.FarMove);
                    _setUpFrames = 1; // It holds the report.
                }
                else if (Seconds > FarTimeoutSeconds)
                {
                    Console.WriteLine($"selfcheck far: FAILED: not complete after {FarTimeoutSeconds} s, tiles={_far.TileCount}");
                    _ok = false;
                    Next(Phase.Done);
                    Quit();
                }

                break;
            case Phase.FarMove:
                _frames.Add(frame);
                UpdateFar(dt, move: true);
                if (Seconds > FarSeconds)
                {
                    ReportFar("moving 20 m/s");
                    Next(Phase.Done);
                    Quit();
                }

                break;
        }
    }

    protected override void OnStep(double dt)
    {
        if (_phase is Phase.FarBuild or Phase.FarMove)
        {
            _world.Step(_camera.Focus);
        }
    }

    protected override void OnDraw()
    {
        Camera camera = _camera.ToCamera(Window.Width, Window.Height);
        if (_phase is Phase.FarBuild or Phase.FarMove)
        {
            var sky = new RenderEnvironment(0.70f, 0.80f, 0.90f, 2048, 4096, Daylight: 1);
            Renderer.Render(camera, sky);
            long start = Stopwatch.GetTimestamp();
            _far.Draw(camera, sky);
            _draw.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            return;
        }

        var environment = new RenderEnvironment(0.70f, 0.80f, 0.90f, 1000, 2000, Daylight: 1);
        Renderer.Render(camera, environment);
        SurfaceMaterial? material = _phase is Phase.WarmOpaque or Phase.Opaque ? _opaque : _phase is Phase.Done ? null : _cutout;
        if (material is not null)
        {
            _meshes.Begin(camera, environment);
            long start = Stopwatch.GetTimestamp();
            _drawn = _meshes.Draw(_mesh, material, _instances);
            _draw.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
    }

    private void Next(Phase phase)
    {
        _phase = phase;
        _began = Stopwatch.GetTimestamp();
        _frames.Clear();
        _update.Clear();
        _draw.Clear();
    }

    private SurfaceMaterial? Compile(string name, Func<SurfaceMaterial> create)
    {
        try
        {
            SurfaceMaterial material = Own(create());
            Console.WriteLine($"selfcheck materials: {name} ok");
            return material;
        }
        catch (InvalidOperationException e)
        {
            // The message carries the log of the driver.
            Console.WriteLine($"selfcheck materials: {name} FAILED: {e.Message}");
            _ok = false;
            return null;
        }
    }

    private void ReportInstances(string name) => Console.WriteLine(
        $"selfcheck perf instances {name}: drawn={_drawn}/{Instances} triangles={_mesh.IndexCount / 3} frame {_frames.Summary()}; "
        + $"draw call {_draw.Summary()}; {FrameTimes.Memory()}");

    private void StartFar()
    {
        _camera.Distance = 60;
        _camera.Focus = new Double3(0, 24, 0);
        _camera.Snap();
        _world.LoadArea(_camera.Focus);
        _far = Own(new FarTerrain(Gl, _view, _world.Field, _look.Material, new FarTerrainOptions { Radius = 4096, Logger = Log }));
    }

    private void UpdateFar(double dt, bool move)
    {
        if (move)
        {
            _camera.Move(0, 20 * dt);
        }

        _camera.Update(dt);
        _view.Update(_camera.Focus);
        long start = Stopwatch.GetTimestamp();
        _far.Update(_camera.Focus);
        _update.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    }

    private void ReportFar(string name) => Console.WriteLine(
        $"selfcheck perf far {name}: frame {_frames.Summary()}; Update {_update.Summary()}; Draw {_draw.Summary()}; {FrameTimes.Memory()}");

    // Four layers of a checkered pattern. With holes, half of the squares are clear, for the cutoff.
    private GlTextureArray Checker(bool holes)
    {
        const int layers = 4;
        var pixels = new byte[TextureSide * TextureSide * 4 * layers];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int x = i / 4 % TextureSide, y = i / 4 / TextureSide % TextureSide;
            bool dark = (((x / 8) + (y / 8)) & 1) != 0;
            pixels[i] = dark ? (byte)70 : (byte)200;
            pixels[i + 1] = dark ? (byte)120 : (byte)180;
            pixels[i + 2] = 80;
            pixels[i + 3] = holes && dark ? (byte)0 : (byte)255;
        }

        return GlTextureArray.Create(Gl, TextureSide, TextureSide, layers, 1, pixels);
    }

    // A wavy square of one metre, 20 by 25 quads: 1,000 triangles.
    private StaticMesh Patch()
    {
        const int across = 20, along = 25;
        var vertices = new byte[(across + 1) * (along + 1) * StaticMesh.VertexStride];
        var indices = new uint[across * along * 6];
        int at = 0;
        for (int z = 0; z <= along; z++)
        {
            for (int x = 0; x <= across; x++, at += StaticMesh.VertexStride)
            {
                Span<byte> vertex = vertices.AsSpan(at, StaticMesh.VertexStride);
                float u = x / (float)across, v = z / (float)along;
                BinaryPrimitives.WriteSingleLittleEndian(vertex, u - 0.5f);
                BinaryPrimitives.WriteSingleLittleEndian(vertex[4..], 0.25f * MathF.Sin(u * MathF.PI) * MathF.Sin(v * MathF.PI));
                BinaryPrimitives.WriteSingleLittleEndian(vertex[8..], v - 0.5f);
                vertex[13] = 127; // The normal points up.
                BinaryPrimitives.WriteSingleLittleEndian(vertex[16..], u);
                BinaryPrimitives.WriteSingleLittleEndian(vertex[20..], v);
                vertex[24..].Fill(255);
            }
        }

        int index = 0;
        for (int z = 0; z < along; z++)
        {
            for (int x = 0; x < across; x++)
            {
                uint a = (uint)((z * (across + 1)) + x), b = a + across + 1;
                indices[index++] = a;
                indices[index++] = b;
                indices[index++] = a + 1;
                indices[index++] = a + 1;
                indices[index++] = b;
                indices[index++] = b + 1;
            }
        }

        return new StaticMesh(Gl, vertices, indices, new Aabb(new Double3(-0.5, 0, -0.5), new Double3(0.5, 0.25, 0.5)));
    }
}
#endif

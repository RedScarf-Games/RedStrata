#if RS_MEASURE
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using RedStrata.App;
using RedStrata.Assets;
using RedStrata.Core.Mathematics;
using RedStrata.Gameplay;
using RedStrata.Measurement;
using RedStrata.Platform;
using RedStrata.Platform.Mobile;
using RedStrata.View;

namespace Terraces.Android;

/// <summary>
/// The device self-check of the real <see cref="TerracesApp"/> on a new world: scripted touches and keys raise, dig and undo, both views are
/// pictured, the OpenGL context is lost once, and frame times are measured while the camera moves. Then the village of the demo is built, a
/// road and a house are added and a building is removed by touch, the village is pictured and measured, and the saved world is opened again. It
/// runs on the game thread, once after every drawn frame. With <see cref="SlopesArgument"/> all of it is done on land with slopes.
/// </summary>
internal sealed partial class SelfCheckRun
{
    public const string Argument = SelfCheck.Argument;
    public const string SlopesArgument = "--selfcheck-slopes";

    private const double TimeoutSeconds = 180;
    private const double WarmupSeconds = 10;
    private const double MeasureSeconds = 30;
    private const int SettleFrames = 180;
    private const int DragFrames = 20;
    private const int Finger = 1;

    private readonly GamePlatform _platform;
    private readonly Action _loseContext;
    private readonly bool _slopes;
    private readonly string _name; // Of the land in the log and in the names of the files.
    private readonly string _saveDirectory;
    private readonly CheckedApp _game = new();
    private readonly FrameTimes _times = new();
    private Phase _phase;
    private int _frame; // Frames since the phase began.
    private long _began = Stopwatch.GetTimestamp();
    private long _last;
    private int _completeFrames;
    private ulong _fresh, _raised, _dug, _undone;
    private byte[] _before = [];
    private bool _ok = true;
    private bool _finished;

    public SelfCheckRun(GamePlatform platform, Action loseContext, bool slopes)
    {
        _platform = platform;
        _loseContext = loseContext;
        _slopes = slopes;
        _name = slopes ? "terraces-slopes" : "terraces";
        _saveDirectory = Path.Combine(platform.DataDirectory, "selfcheck-" + _name);
        _game.Exiting = RememberSaved;
    }

    private enum Phase
    {
        Load,
        Raise,
        AfterRaise,
        Dig,
        AfterDig,
        Undo,
        Perspective,
        Parallel,
        BeforeLoss,
        AfterLoss,
        WarmPerspective,
        MeasurePerspective,
        WarmParallel,
        MeasureParallel,
        Village,
        AddRoad,
        AddHouse,
        Remove,
        VillagePerspective,
        VillageParallel,
        WarmVillageParallel,
        MeasureVillageParallel,
        WarmVillagePerspective,
        MeasureVillagePerspective,
        Done,
    }

    private double Seconds => Stopwatch.GetElapsedTime(_began).TotalSeconds;

    public int Run()
    {
        if (Directory.Exists(_saveDirectory))
        {
            Directory.Delete(_saveDirectory, recursive: true);
        }

        int code = _game.Run(_platform, _slopes ? ["--save", _saveDirectory, "--smooth"] : ["--save", _saveDirectory]);
        Check(code == 0, $"the game ended with {code}");
        Check(_finished, $"the script stopped in phase {_phase}");
        if (_finished)
        {
            Reopen();
        }

        Console.WriteLine("selfcheck result: " + (_ok ? "ok" : "DIFFERENT"));
        return _ok ? 0 : 1;
    }

    public void Frame(MobileSession session)
    {
        if (_phase == Phase.Done)
        {
            return;
        }

        try
        {
            Step(session);
        }
        catch (Exception e)
        {
            Check(false, $"{e}");
            Finish();
        }
    }

    private void Step(MobileSession session)
    {
        GameWorld world = _game.World;
        WorldView view = _game.View;
        IGameWindow window = _game.Screen;
        _completeFrames = view.IsComplete ? _completeFrames + 1 : 0;
        int frame = _frame++;
        bool measuring = Measuring;
        if (!measuring && Seconds > TimeoutSeconds)
        {
            Check(false, $"phase {_phase} did not end in {TimeoutSeconds} s");
            Finish();
            return;
        }

        switch (_phase)
        {
            case Phase.Load when _completeFrames > SettleFrames:
                Check(world.Voxels.Materials.HasSmooth == _slopes, "the land has the shape that was asked for");
                Console.WriteLine($"selfcheck {_name}: new land complete after {Seconds:F1} s, surface {window.Width}x{window.Height}");
                _fresh = Land(world);
                Next(Phase.Raise);
                break;
            case Phase.Raise:
                if (Drag(session, window, frame, 0.25))
                {
                    Next(Phase.AfterRaise);
                }

                break;
            case Phase.AfterRaise when frame > 30:
                _raised = Land(world);
                Check(_raised != _fresh, "a drag with the raise tool changes the land");
                Press(session, Key.D1, down: true);
                Next(Phase.Dig);
                break;
            case Phase.Dig:
                if (frame == 0)
                {
                    Press(session, Key.D1, down: false);
                }
                else if (Drag(session, window, frame - 1, 0.6))
                {
                    Next(Phase.AfterDig);
                }

                break;
            case Phase.AfterDig when frame > 30:
                _dug = Land(world);
                Check(_dug != _raised, "a drag with the dig tool changes the land");
                Press(session, Key.Z, down: true);
                Next(Phase.Undo);
                break;
            case Phase.Undo:
                if (frame == 0)
                {
                    Press(session, Key.Z, down: false);
                }
                else if (frame > 30)
                {
                    _undone = Land(world);
                    Check(_undone == _raised, "undo brings back the land from before the digging");
                    Console.WriteLine($"selfcheck {_name}: fresh={_fresh:X16} raised={_raised:X16} dug={_dug:X16} undone={_undone:X16}");
                    Next(Phase.Perspective);
                }

                break;
            case Phase.Perspective when frame > SettleFrames && view.IsComplete:
                Picture(window, "perspective");
                Press(session, Key.V, down: true);
                Next(Phase.Parallel);
                break;
            case Phase.Parallel:
                if (frame == 0)
                {
                    Press(session, Key.V, down: false);
                }
                else if (frame > SettleFrames && view.IsComplete)
                {
                    Check(_game.Camera.Orthographic, "the V key switches to the parallel view");
                    Picture(window, "parallel");
                    Press(session, Key.V, down: true);
                    Next(Phase.BeforeLoss);
                }

                break;
            case Phase.BeforeLoss:
                if (frame == 0)
                {
                    Press(session, Key.V, down: false);
                }
                else if (frame > SettleFrames && view.IsComplete)
                {
                    _before = Picture(window, "before-loss");
                    _loseContext();
                    Next(Phase.AfterLoss);
                }

                break;
            case Phase.AfterLoss when frame > SettleFrames && _completeFrames > SettleFrames:
                Compare(_before, Picture(window, "after-loss"));
                _before = [];
                Next(Phase.WarmPerspective);
                break;
            case Phase.WarmPerspective:
                Fly();
                if (Seconds > WarmupSeconds)
                {
                    Next(Phase.MeasurePerspective);
                }

                break;
            case Phase.MeasurePerspective:
                Fly();
                if (Measure("perspective"))
                {
                    Press(session, Key.V, down: true);
                    Next(Phase.WarmParallel);
                }

                break;
            case Phase.WarmParallel:
                if (frame == 0)
                {
                    Press(session, Key.V, down: false);
                }

                Fly();
                if (Seconds > WarmupSeconds)
                {
                    Next(Phase.MeasureParallel);
                }

                break;
            case Phase.MeasureParallel:
                Fly();
                if (Measure("parallel"))
                {
                    Press(session, Key.V, down: true);
                    Next(Phase.Village);
                }

                break;
            default:
                VillageStep(session, window, view, frame);
                break;
        }
    }

    private void Next(Phase phase)
    {
        _phase = phase;
        _frame = 0;
        _began = Stopwatch.GetTimestamp();
        _last = 0;
        _completeFrames = 0;
        _times.Clear();
    }

    private void Finish()
    {
        _phase = Phase.Done;
        _game.End();
    }

    private void Check(bool passed, string what)
    {
        if (!passed)
        {
            _ok = false;
            Console.WriteLine($"selfcheck {_name}: FAILED: {what}");
        }
    }

    // One finger goes down, moves to the right for some frames and goes up. True when it is up. Places are parts of the screen.
    private static bool Drag(MobileSession session, IGameWindow window, int frame, double from, double height = 0.5, double length = 0.15)
    {
        float x = (float)(window.Width * (from + (length * Math.Min(frame, DragFrames) / DragFrames)));
        float y = (float)(window.Height * height);
        TouchPhase phase = frame == 0 ? TouchPhase.Began : frame > DragFrames ? TouchPhase.Ended : TouchPhase.Held;
        session.Touch(new TouchEvent(Finger, phase, x, y));
        return phase == TouchPhase.Ended;
    }

    private static void Press(MobileSession session, Key key, bool down) => session.Key(key, down);

    private static ulong Land(GameWorld world) => SelfCheck.Hash(world, out _);

    // Forward while turning: a circle of about 30 m radius around the worked land.
    private void Fly()
    {
        long now = Stopwatch.GetTimestamp();
        double dt = _last == 0 ? 0 : Math.Min((now - _last) / (double)Stopwatch.Frequency, 0.1);
        OrbitCamera camera = _game.Camera;
        camera.Yaw += 0.25 * dt;
        camera.Move(0, 8 * dt);
        Sample(now);
    }

    private bool Measuring =>
        _phase is Phase.MeasurePerspective or Phase.MeasureParallel or Phase.MeasureVillagePerspective or Phase.MeasureVillageParallel;

    // The time of the frame that ends now. The first frame of a phase has none, so that the work between two phases is not measured.
    private void Sample(long now)
    {
        if (Measuring && _last != 0)
        {
            _times.Add(Stopwatch.GetElapsedTime(_last, now).TotalMilliseconds);
        }

        _last = now;
    }

    private bool Measure(string name)
    {
        if (Seconds < MeasureSeconds)
        {
            return false;
        }

        Console.WriteLine($"selfcheck perf {_name} {name}: {_times.Summary()}; {FrameTimes.Memory()}");
        return true;
    }

    private byte[] Picture(IGameWindow window, string name)
    {
        byte[] pixels = Screenshot.ReadRgba(window);
        string path = Path.Combine(_platform.DataDirectory, $"selfcheck-{_name}-{name}.png");
        Screenshot.Write(path, window.Width, window.Height, pixels);
        Console.WriteLine($"selfcheck {_name}: picture {path}");
        return pixels;
    }

    private void Compare(byte[] before, byte[] after)
    {
        if (before.Length != after.Length || before.Length == 0)
        {
            Check(false, $"the pictures around the context loss have {before.Length} and {after.Length} bytes");
            return;
        }

        int different = 0;
        for (int at = 0; at < before.Length; at += 4)
        {
            if (Math.Abs(before[at] - after[at]) > 8 || Math.Abs(before[at + 1] - after[at + 1]) > 8 || Math.Abs(before[at + 2] - after[at + 2]) > 8)
            {
                different++;
            }
        }

        double percent = different * 400.0 / before.Length;
        Console.WriteLine($"selfcheck {_name}: context lost and restored, {percent:F3} % of the pixels differ");
        Check(percent < 0.5, "the picture after the context loss is the one from before");
    }

    // Just before the last save. Nothing moves after that.
    private void RememberSaved()
    {
        if (!_finished)
        {
            return;
        }

        _savedLand = Land(_game.World);
        _saved = State(_game.Village);
        _savedGround = Ground(_game.World, _game.Village);
        _savedWater = _game.Village.Water.Total();
    }

    // The game saved as it ended. A second opening in the same process reads that save.
    private void Reopen()
    {
        using GameWorld world = Terraces.Land.Open(_saveDirectory, out Land land, 8, _platform.WorkerThreads, smooth: _slopes);
        using AssetPack pack = AssetPack.Open(Village.PackPath, _platform.Assets);
        var village = new Village(world, land, pack); // Before the area is loaded, so that the buildings appear.
        world.LoadArea(default);
        ulong reopened = Land(world);
        VillageState state = State(village);
        GroundState ground = Ground(world, village);
        Console.WriteLine($"selfcheck {_name}: saved land={_savedLand:X16} {_saved} {_savedGround}");
        Console.WriteLine($"selfcheck {_name}: reopened land={reopened:X16} {state} {ground}");
        Check(reopened == _savedLand, "the reopened land is the saved one");
        Check(state.Buildings == _saved.Buildings && state.BuildingsHash == _saved.BuildingsHash, "the reopened buildings are the saved ones");
        Check(state.Roads == _saved.Roads && state.RoadsHash == _saved.RoadsHash, "the reopened roads are the saved ones");
        Check(ground.Shape == _savedGround.Shape, "the reopened ground has the saved slopes");
        Check(ground.WetColumns > 0 && ground == _savedGround, "the reopened water is the saved one, column by column");
        double volume = _savedWater / (double)Water.Metre, now = village.Water.Total() / (double)Water.Metre;
        Console.WriteLine($"selfcheck {_name}: all water {volume:F1} m3, reopened {now:F1} m3"); // The game may have had more regions loaded.
    }

    /// <summary>The game, with what the engine shows only to the game itself.</summary>
    private sealed class CheckedApp : TerracesApp
    {
        /// <summary>Called before the last save.</summary>
        public Action? Exiting { get; set; }

        public IGameWindow Screen => Window;

        public void End() => Quit();

        protected override void OnExit()
        {
            Exiting?.Invoke();
            base.OnExit();
        }
    }
}
#endif

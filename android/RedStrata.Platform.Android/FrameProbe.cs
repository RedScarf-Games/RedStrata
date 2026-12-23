#if RS_DIAGNOSTICS
using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using RedStrata.Core.Diagnostics;

namespace RedStrata.Platform.Android;

/// <summary>What the app knows about its world at the end of a frame, for the measurements of a debuggable build.</summary>
public readonly record struct FrameState(bool HasWorld, bool Complete, int Radius, int Queue, double X, double Z, long StepsSinceSave, int Mobs, bool LoadingScreen = false);

/// <summary>
/// Measurements of a debuggable build, asked for with the intent extra <c>diagnostics</c>: every ten seconds one line with frame times, the
/// errors OpenGL ES reports, and when the first frame with ground in it was shown. Game thread only.
/// </summary>
internal sealed unsafe partial class FrameProbe
{
    private const int Capacity = 4096;
    private const int MaxLoggedErrors = 32;
    private const uint Rgba = 0x1908;
    private const uint UnsignedByte = 0x1401;
    private const string Gles = "libGLESv3.so";

    private readonly Logger _log;
    private readonly long _processStart = global::Android.OS.Process.StartElapsedRealtime;
    private readonly double[] _frames = new double[Capacity];
    private readonly double[] _work = new double[Capacity];
    private int _count;
    private long _last;
    private long _beforeSwap;
    private long _window;
    private int _errors;
    private bool _shown;
    private bool _ground;

    // Frames of 25 ms and more, one line each, with what the runtime did meanwhile.
    private const double LongFrame = 25;
    private const int MaxLongFrames = 200;
    private const int Loading = 0, Walking = 1, Standing = 2, Menu = 3;
    private const int Buckets = 5000; // tenths of a millisecond
    private static readonly string[] Names = ["loading", "walking", "standing", "no world"];
    private readonly int[][] _histograms = [new int[Buckets], new int[Buckets], new int[Buckets], new int[Buckets]];
    private readonly int[] _totals = new int[4];
    private readonly int[] _reported = new int[4];
    private readonly double[] _sums = new double[4];
    private readonly double[] _worst = new double[4];
    private readonly int[] _mostMobs = new int[4];
    private FrameState _state;
    private bool _completed;
    private long _worldSince;
    private long _loadingSince;
    private int _loadingFrames;
    private long _incompleteSince;
    private long _movedAt;
    private int _longFrames;
    private int _completions;
    private long _jit;
    private long _methods;
    private int _gen0;
    private int _gen2;

    /// <summary>Read once per frame on the game thread.</summary>
    public Func<FrameState>? State { get; set; }

    public FrameProbe(ILogSink log) => _log = new Logger(log, "Frames");

    /// <summary>The window is gone, so the time until the next frame is not a frame.</summary>
    public void Interrupt() => _last = 0;

    public void BeforeSwap(int width, int height)
    {
        _beforeSwap = Stopwatch.GetTimestamp();
        for (int i = 0; i < 8; i++)
        {
            int error = glGetError();
            if (error == 0)
            {
                break;
            }

            if (_errors++ < MaxLoggedErrors)
            {
                _log.Warn($"OpenGL ES error 0x{error:X} in frame {_count} of this period.");
            }
        }

        if (!_ground && width > 0 && height > 0)
        {
            // A point below the crosshair shows the ground as soon as the world is there: neither black nor the sky of the sample.
            byte* pixel = stackalloc byte[4];
            glReadPixels(width / 2, height / 5, 1, 1, Rgba, UnsignedByte, pixel);
            if (pixel[0] + pixel[1] + pixel[2] > 24 && !(pixel[2] > 200 && pixel[0] > 100))
            {
                _ground = true;
                Since("First frame with ground");
            }
        }
    }

    public void AfterSwap(int interval, int refreshRate)
    {
        long now = Stopwatch.GetTimestamp();
        if (!_shown)
        {
            _shown = true;
            Since("First frame");
        }

        // A suspension is not a frame: it interrupts the probe. The limit only keeps a forgotten one out.
        if (_last != 0 && now - _last < 5 * Stopwatch.Frequency && _count < Capacity)
        {
            double frame = Milliseconds(now - _last);
            _frames[_count] = frame;
            _work[_count] = Milliseconds(_beforeSwap - _last);
            _count++;
            Follow(now, frame, _work[_count - 1]);
        }

        _last = now;
        if (_window == 0)
        {
            _window = now;
        }
        else if (now - _window >= 10 * Stopwatch.Frequency || _count == Capacity)
        {
            Report(interval, refreshRate);
            _window = now;
        }
    }

    private void Report(int interval, int refreshRate)
    {
        if (_count > 0)
        {
            Span<double> frames = _frames.AsSpan(0, _count);
            Span<double> work = _work.AsSpan(0, _count);
            double frameSum = 0;
            double workSum = 0;
            for (int i = 0; i < _count; i++)
            {
                frameSum += frames[i];
                workSum += work[i];
            }

            frames.Sort();
            work.Sort();
            _log.Info(string.Create(CultureInfo.InvariantCulture,
                $"frames={_count} frame avg={frameSum / _count:F2} p95={At(frames, 95):F2} p99={At(frames, 99):F2} worst={frames[^1]:F2} ms; before swap avg={workSum / _count:F2} p95={At(work, 95):F2} ms; interval={interval} refresh={refreshRate} glErrors={_errors}"));
        }

        _count = 0;
        ReportPhases();
        _last = Stopwatch.GetTimestamp(); // Sorting and writing are not part of the next frame.
    }

    private void Follow(long now, double frame, double work)
    {
        FrameState state = State?.Invoke() ?? default;
        long jit = System.Runtime.JitInfo.GetCompilationTime().Ticks;
        long methods = System.Runtime.JitInfo.GetCompiledMethodCount();
        int gen0 = GC.CollectionCount(0);
        int gen2 = GC.CollectionCount(GC.MaxGeneration);

        bool opened = state.HasWorld && !_state.HasWorld;
        if (opened)
        {
            _worldSince = now - (long)(frame * Stopwatch.Frequency / 1000);
            _completed = false;
            _incompleteSince = _worldSince;
            _log.Info(string.Create(CultureInfo.InvariantCulture, $"World first seen at {Uptime()} ms, at the end of a frame of {frame:F1} ms."));
        }
        else if (!state.HasWorld && _state.HasWorld)
        {
            _log.Info($"World closed at {Uptime()} ms.");
            ReportPhases();
        }

        if (state.LoadingScreen)
        {
            if (!_state.LoadingScreen)
            {
                _loadingSince = now;
                _loadingFrames = 0;
                _log.Info($"Loading screen first shown at {Uptime()} ms.");
            }

            _loadingFrames++;
        }
        else if (_state.LoadingScreen)
        {
            _log.Info(string.Create(CultureInfo.InvariantCulture,
                $"Loading screen gone at {Uptime()} ms, {Milliseconds(now - _loadingSince):F0} ms and {_loadingFrames} frames after it was first shown."));
        }

        if (state.HasWorld)
        {
            if (Math.Abs(state.X - _state.X) + Math.Abs(state.Z - _state.Z) > 0.001 && !opened)
            {
                _movedAt = now;
            }

            if (state.Radius != _state.Radius)
            {
                _log.Info($"Radius {state.Radius} at {Uptime()} ms.");
            }

            if (!state.Complete && _state.Complete)
            {
                _incompleteSince = now;
            }
            else if (state.Complete && !_state.Complete && (!_completed || now - _incompleteSince >= Stopwatch.Frequency) && _completions++ < 60)
            {
                _log.Info(string.Create(CultureInfo.InvariantCulture,
                    $"View complete at {Uptime()} ms, radius {state.Radius}, {Milliseconds(now - _worldSince):F0} ms after the world opened, {Milliseconds(now - _incompleteSince):F0} ms after it was last complete or new."));
            }

            if (state.StepsSinceSave < _state.StepsSinceSave && !opened)
            {
                _log.Info(string.Create(CultureInfo.InvariantCulture,
                    $"Autosave began at {Uptime()} ms, in a frame of {frame:F1} ms (before swap {work:F1})."));
            }
        }

        int phase = !state.HasWorld ? Menu : !_completed ? Loading : now - _movedAt < Stopwatch.Frequency / 2 ? Walking : Standing;
        _completed |= state.HasWorld && state.Complete;
        _histograms[phase][Math.Clamp((int)(frame * 10), 0, Buckets - 1)]++;
        _totals[phase]++;
        _sums[phase] += frame;
        _worst[phase] = Math.Max(_worst[phase], frame);
        _mostMobs[phase] = Math.Max(_mostMobs[phase], state.Mobs);

        if (frame >= LongFrame && _longFrames++ < MaxLongFrames)
        {
            _log.Info(string.Create(CultureInfo.InvariantCulture,
                $"Long frame at {Uptime()} ms: {frame:F1} ms (before swap {work:F1}), {Names[phase]}; jit {Milliseconds(TimeSpan.FromTicks(jit - _jit)):F1} ms on all threads, {methods - _methods} methods; gc {gen0 - _gen0}/{gen2 - _gen2}; queue {state.Queue}."));
        }

        _state = state;
        (_jit, _methods, _gen0, _gen2) = (jit, methods, gen0, gen2);
    }

    private void ReportPhases()
    {
        for (int phase = 0; phase < _totals.Length; phase++)
        {
            int total = _totals[phase];
            if (total == _reported[phase])
            {
                continue;
            }

            _reported[phase] = total;
            _log.Info(string.Create(CultureInfo.InvariantCulture,
                $"Phase {Names[phase]}: frames={total} seconds={_sums[phase] / 1000:F1} avg={_sums[phase] / total:F2} p95={Percentile(phase, 95):F1} p99={Percentile(phase, 99):F1} worst={_worst[phase]:F1} ms, most mobs {_mostMobs[phase]}; jit so far {TimeSpan.FromTicks(_jit).TotalMilliseconds:F0} ms, {_methods} methods."));
        }
    }

    private double Percentile(int phase, int percent)
    {
        int left = Math.Min(_totals[phase] - 1, (int)((long)_totals[phase] * percent / 100));
        for (int i = 0; i < Buckets; i++)
        {
            left -= _histograms[phase][i];
            if (left < 0)
            {
                return i / 10.0;
            }
        }

        return _worst[phase];
    }

    private long Uptime() => global::Android.OS.SystemClock.ElapsedRealtime() - _processStart;

    private static double Milliseconds(TimeSpan time) => time.TotalMilliseconds;

    private void Since(string what) =>
        _log.Info($"{what} {(global::Android.OS.SystemClock.ElapsedRealtime() - _processStart)} ms after the process started.");

    private static double At(ReadOnlySpan<double> sorted, int percent) => sorted[Math.Min(sorted.Length - 1, sorted.Length * percent / 100)];

    private static double Milliseconds(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    [LibraryImport(Gles)]
    private static partial int glGetError();

    [LibraryImport(Gles)]
    private static partial void glReadPixels(int x, int y, int width, int height, uint format, uint type, byte* pixels);
}
#endif

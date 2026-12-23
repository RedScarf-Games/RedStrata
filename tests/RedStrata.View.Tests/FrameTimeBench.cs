using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.Gameplay;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Render.GL;
using RedStrata.Testing;
using RedStrata.World;

namespace RedStrata.View.Tests;

/// <summary>
/// Frame times of a game whose player moves at 12 metres per second into new terrain, in a hidden window without vsync. It
/// prints the times and the slowest frames by stage. It fails only if the world is not complete, because other programs on
/// the machine make single frames slow. Needs Windows and a graphics driver.
/// </summary>
public sealed class FrameTimeBench
{
    private const double Speed = 12, Seconds = 12, Step = 1.0 / 60;
    private static readonly string[] Stages = ["events", "step", "view", "draw", "swap"];

    [Test(Category = "slow")]
    public void FramesWhileMoving()
    {
        // Otherwise the workers and other programs often take the processor from this thread for tens of milliseconds.
        Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
        foreach (int radius in new[] { 8, 16, 32 })
        {
            string directory = Path.Combine(Path.GetTempPath(), "redstrata-frames-" + Guid.NewGuid().ToString("N"));
            try
            {
                Run(directory, radius);
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static void Run(string directory, int radius)
    {
        using IDesktopWindow window = Win32GameWindow.Create(new GameWindowOptions { Title = "RedStrata frame times", Width = 1280, Height = 720, VSync = false, Hidden = true });
        using var renderer = new VoxelRenderer(new GlApi(window.GetProcAddress));
        var blocks = new BlockSet();
        var hills = new Hills(blocks);
        using GameWorld world = GameWorld.Open(new GameWorldOptions(directory, 1, blocks.Registry, hills) { ViewRadius = radius });
        using var view = new WorldView(renderer, world.Columns, BlockLooks.FromColors(blocks.Registry, blocks.Colors));
        var frames = new Frames();
        var eye = new Double3(8, 90, 8);
        world.LoadArea(eye);

        double loaded = 0, last = 0, pending = 0;
        while (!view.IsComplete && loaded < 60)
        {
            loaded += last = Frame(0);
        }

        Assert.True(view.IsComplete, "the first load takes more than a minute");
        frames.Count = 0;
        TimeSpan pause = GC.GetTotalPauseDuration();
        long allocated = GC.GetTotalAllocatedBytes();
        int collections = GC.CollectionCount(0);
        double moved = 0;
        while (moved < Seconds)
        {
            last = Frame(Speed);
            moved += last;
        }

        pause = GC.GetTotalPauseDuration() - pause;
        allocated = GC.GetTotalAllocatedBytes() - allocated;
        collections = GC.CollectionCount(0) - collections;
        double behind = 0;
        while (!view.IsComplete && behind < 30)
        {
            behind += last = Frame(0);
        }

        frames.Print($"radius {radius}: loaded in {loaded:F1} s, complete {behind:F1} s after the end, {allocated >> 20} MB allocated, {collections} GCs with {pause.TotalMilliseconds:F0} ms, {renderer.SectionCount} sections");
        Assert.True(view.IsComplete, "the view is not complete");

        double Frame(double speed)
        {
            frames.Begin();
            window.PumpEvents();
            frames.End(0);
            eye += new Double3(speed * last * 0.8, 0, speed * last * 0.6);
            for (pending += Math.Min(last, 0.25); pending >= Step; pending -= Step)
            {
                world.Step(eye);
            }

            frames.End(1);
            view.Update(eye);
            frames.End(2);
            var camera = new Camera(eye, 0.927, -0.3, 1.22, window.Width, window.Height);
            renderer.Render(camera, new RenderEnvironment(0.55f, 0.72f, 0.95f, radius * 11, radius * 16, 1));
            frames.End(3);
            window.SwapBuffers();
            frames.End(4);
            return frames.Finish();
        }
    }

    /// <summary>Time per stage of every frame, in milliseconds.</summary>
    private sealed class Frames
    {
        private readonly float[] _times = new float[2_000_000];
        private long _start, _last;

        public int Count { get; set; }

        public void Begin() => _start = _last = Stopwatch.GetTimestamp();

        public void End(int stage)
        {
            long now = Stopwatch.GetTimestamp();
            _times[(Count * Stages.Length) + stage] = (float)Stopwatch.GetElapsedTime(_last, now).TotalMilliseconds;
            _last = now;
        }

        /// <summary>Ends the frame and returns its length in seconds.</summary>
        public double Finish()
        {
            Count = Math.Min(Count + 1, (_times.Length / Stages.Length) - 1);
            return Stopwatch.GetElapsedTime(_start, _last).TotalSeconds;
        }

        public void Print(string title)
        {
            var totals = new float[Count];
            var order = new int[Count];
            for (int i = 0; i < Count; i++)
            {
                order[i] = i;
                foreach (float ms in Of(i))
                {
                    totals[i] -= ms; // negative, so that the slowest come first
                }
            }

            Array.Sort(totals, order);
            int above = 0;
            while (above < Count && totals[above] < -1000.0 / 60)
            {
                above++;
            }

            var text = new StringBuilder(title).AppendLine();
            text.AppendLine(CultureInfo.InvariantCulture, $"  {Count} frames: median {-totals[Count / 2]:F2}, 99% {-totals[Count / 100]:F2}, 99.9% {-totals[Count / 1000]:F2}, max {-totals[0]:F2} ms, {above} above 16.7 ms");
            for (int stage = 0; stage < Stages.Length; stage++)
            {
                var times = new float[Count];
                for (int i = 0; i < Count; i++)
                {
                    times[i] = Of(i)[stage];
                }

                Array.Sort(times);
                text.AppendLine(CultureInfo.InvariantCulture, $"  {Stages[stage],-8} median {times[Count / 2]:F2}, 99% {times[Count * 99 / 100]:F2}, max {times[^1]:F2} ms");
            }

            for (int i = 0; i < Math.Min(Count, 6); i++)
            {
                text.Append(CultureInfo.InvariantCulture, $"  slow: {-totals[i]:F1} ms =");
                for (int stage = 0; stage < Stages.Length; stage++)
                {
                    text.Append(CultureInfo.InvariantCulture, $" {Stages[stage]} {Of(order[i])[stage]:F1}");
                }

                text.AppendLine();
            }

            Console.Write(text);
        }

        private ReadOnlySpan<float> Of(int frame) => _times.AsSpan(frame * Stages.Length, Stages.Length);
    }

    private sealed class Hills(BlockSet blocks) : HeightGenerator("test:hills", 1)
    {
        private readonly MaterialId _grass = blocks.Add("t:grass", 0x5CA840);
        private readonly MaterialId _stone = blocks.Add("t:stone", 0x8C8C91);

        protected override int HeightAt(ulong seed, int x, int z) => 48 + (int)(Noise.Fbm2(seed, x / 64.0, z / 64.0, octaves: 4) * 28);

        protected override MaterialId BlockAt(ulong seed, int x, int y, int z, int depth) => depth == 0 ? _grass : _stone;
    }
}

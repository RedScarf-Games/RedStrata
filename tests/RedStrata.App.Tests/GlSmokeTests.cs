using System;
using System.Diagnostics;
using System.IO;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.IO;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Render.GL;
using RedStrata.Testing;

namespace RedStrata.App.Tests;

/// <summary>A real run of a second. Its window is hidden.</summary>
public sealed class GlSmokeTests
{
    private sealed class SmokeApp() : GameApp(new GameSettings { Title = "RedStrata App smoke test", Width = 321, Height = 200, StepsPerSecond = 20, LogDirectory = "" })
    {
        private RenderTarget _target = null!;

        public int Steps, Frames;
        public double Length;
        public bool MouseWasCaptured, WasVisible, AlphaInRange = true;

        protected override void OnLoad()
        {
            _target = Own(new RenderTarget(Gl));
            _target.Resize(8, 8);
        }

        protected override void OnFrame(double dt)
        {
            Frames++;
            MouseWasCaptured |= Input.MouseCaptured || Window.MouseCaptured;
        }

        protected override void OnStep(double dt) => Steps++;

        protected override void OnDraw()
        {
            if (FrameCount > 0)
            {
                _target.End();
            }

            AlphaInRange &= StepAlpha is >= 0 and <= 1;
            var camera = new Camera(default, 0, 0, 1.2, Window.Width, Window.Height);
            Renderer.Render(camera, new RenderEnvironment(0, 0, 1, FogStart: 60, FogEnd: 96, Daylight: 1));
            Hud.Begin(Window.Width, Window.Height);
            Hud.DrawRect(0, 0, 100, 50, 1, 0, 0, 1);
            Hud.End();

            // A target left bound must not end up in the screenshot.
            _target.Begin();
        }

        protected override void OnExit()
        {
            Length = Elapsed;
            using Process process = Process.GetCurrentProcess();
            WasVisible = process.MainWindowHandle != 0; // Finds only visible windows.
        }
    }

    private sealed class Fonts(bool opens) : IFontRasterizer
    {
        public int Opened, Closed;
        public bool Disposed;

        public bool TryOpen(string family, float pixelSize, bool bold, out int font, out FontMetrics metrics)
        {
            Assert.False(Disposed);
            font = opens ? ++Opened : 0;
            metrics = new FontMetrics(pixelSize, 0, pixelSize);
            return opens;
        }

        public bool TryMeasure(int font, int codePoint, out GlyphMetrics m)
        {
            m = new GlyphMetrics(0, 0, 0, 0, 5);
            return true;
        }

        public bool Rasterize(int font, int codePoint, Span<byte> alpha8) => true;

        public void Close(int font) => Closed++;

        public void Dispose() => Disposed = true;
    }

    private sealed class FontApp(ILogSink log, IFontRasterizer? own = null)
        : GameApp(new GameSettings { Title = "RedStrata fonts", Width = 64, Height = 64, LogDirectory = "", LogSink = log })
    {
        public float SystemWidth, BuiltInWidth, OwnWidth;

        protected override void OnLoad()
        {
            SystemWidth = Hud.MeasureText("ii", 16, false);
            Hud.SetFont(null);
            BuiltInWidth = Hud.MeasureText("ii", 16, false);
            if (own is not null) Hud.SetFont(Own(own));
            OwnWidth = Hud.MeasureText("ii", 16, false);
            Quit();
        }
    }

    private sealed class Warnings : ILogSink
    {
        public int Count;

        public void Write(LogLevel level, string category, string message, Exception? error) => Count += level == LogLevel.Warning ? 1 : 0;
    }

    [Test(Category = "gl")]
    public void TheHudStartsWithTheSystemFontIfThereIsOne()
    {
        var log = new Warnings();
        var fonts = new Fonts(true);
        FontApp app = Run(() => fonts);
        Assert.Equal((10f, 32f, 32f), (app.SystemWidth, app.BuiltInWidth, app.OwnWidth));
        Assert.Equal((1, 1, true), (fonts.Opened, fonts.Closed, fonts.Disposed));

        fonts = new Fonts(true);
        var own = new Fonts(true);
        app = Run(() => fonts, own);
        Assert.Equal((10f, 10f), (app.SystemWidth, app.OwnWidth));
        Assert.True(fonts.Disposed && own.Disposed && own.Opened == 1);

        Assert.Equal(32f, Run(() => new Fonts(false)).SystemWidth);
        Assert.Equal(32f, Run(() => null).SystemWidth);
        Assert.Equal(32f, Run(null).SystemWidth);
        Assert.Equal(0, log.Count);
        Assert.Equal(32f, Run(() => throw new InvalidOperationException("No fonts.")).SystemWidth);
        Assert.Equal(1, log.Count);

        FontApp Run(Func<IFontRasterizer?>? create, IFontRasterizer? own = null)
        {
            GamePlatform platform = Win32Platform.Create("redstrata-tests") with { CreateFonts = create };
            var app = new FontApp(log, own);
            Assert.Equal(0, app.Run(platform, ["--seconds", "1"]));
            return app;
        }
    }

    [Test(Category = "gl")]
    public void ATimedRunWithAScreenshot()
    {
        string directory = Path.Combine(Path.GetTempPath(), "rs-app-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "smoke.bmp");
        try
        {
            var app = new SmokeApp();
            Assert.Equal(0, app.Run(Win32GameWindow.Create, ["--seconds", "1", "--screenshot", path]));
            Assert.InRange(app.Length, 1, 3);
            Assert.InRange(app.Steps, 10, 21);
            Assert.True(app.Frames > 5 && app.AlphaInRange);
            Assert.False(app.MouseWasCaptured || app.WasVisible);

            byte[] bmp = new PhysicalFileSystem().ReadAllBytes(path);
            int stride = (321 * 3 + 3) & ~3;
            Assert.Equal(54 + stride * 200, bmp.Length);
            Assert.Equal("0 0 255", Pixel(10, 10));    // Blue, green, red of the rectangle in the top left corner.
            Assert.Equal("255 0 0", Pixel(200, 100));  // The sky.
            Assert.Equal("255 0 0", Pixel(10, 190));

            string Pixel(int x, int y)
            {
                int at = 54 + (199 - y) * stride + x * 3;
                return $"{bmp[at]} {bmp[at + 1]} {bmp[at + 2]}";
            }
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }
}

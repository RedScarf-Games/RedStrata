using System;
using System.IO;
using System.Linq;
using RedStrata.Assets;
using RedStrata.Assets.Images;
using RedStrata.Assets.Pipeline.Cooking;
using RedStrata.Core.Jobs;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Render.GL;
using RedStrata.Testing;

namespace RedStrata.Fonts.Tests;

/// <summary>The way of a font from a source file through cooking to text on the screen.</summary>
public sealed unsafe class FontAssetTests
{
    [Test]
    public void AFontIsCookedAndLoaded()
    {
        string root = Path.Combine(Path.GetTempPath(), "rs-fonts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            byte[] source = SyntheticFonts.Cff();
            File.WriteAllBytes(Path.Combine(root, "text.otf"), source);
            File.WriteAllBytes(Path.Combine(root, "text.ttf"), SyntheticFonts.TrueType());
            File.WriteAllBytes(Path.Combine(root, "broken.otf"), source[..40]);
            using var jobs = new JobScheduler(1);
            CookReport report = new AssetCooker(ProcessorRegistry.CreateDefault(), PlatformProfile.Desktop, jobs, null).Cook(root);
            Assert.Equal(1, report.Failed);
            Assert.True(report.Errors.Single().Path.EndsWith("broken.otf", StringComparison.Ordinal));
            CookedAsset cooked = report.Assets.Single(a => a.Path.EndsWith("text.otf", StringComparison.Ordinal));
            Assert.Equal(AssetTypes.Font, cooked.FourCC);
            FontFile font = new FontLoader().Parse(cooked.Data, null!);
            Assert.True(font.HasGlyph(SyntheticFonts.Box));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Hidden window. Uses an installed .otf if there is one, and leaves a picture for a person.</summary>
    [Test(Category = "gl")]
    public void TheHudDrawsTextWithAFontFile()
    {
        const int width = 720, height = 220;
        using IGameWindow window = Win32GameWindow.Create(new GameWindowOptions { Title = "RedStrata font test", Width = width, Height = height, Hidden = true });
        var gl = new GlApi(window.GetProcAddress);
        using var hud = new HudRenderer(gl);
        using var system = new Win32FontRasterizer();
        using var fonts = new FontSet(system);
        string installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "MiriamLibre-Regular.otf");
        fonts.Add("Game", FontFile.Load(File.Exists(installed) ? File.ReadAllBytes(installed) : SyntheticFonts.Cff()));
        hud.SetFont(fonts, "Game");
        window.PumpEvents();
        ((delegate* unmanaged<float, float, float, float, void>)window.GetProcAddress("glClearColor"))(0, 0, 0, 1);
        ((delegate* unmanaged<uint, void>)window.GetProcAddress("glClear"))(0x4000);
        hud.Begin(width, height);
        float y = 10;
        foreach (float size in new[] { 14f, 20f, 32f, 64f })
        {
            hud.DrawText("ABCDEF The quick brown fox 0123", 10, y, size, 0xffffffff, false);
            y += size * 1.4f;
        }

        hud.End();
        byte[] pixels = new byte[width * height * 4];
        fixed (byte* p = pixels)
        {
            ((delegate* unmanaged<int, int, int, int, uint, uint, void*, void>)window.GetProcAddress("glReadPixels"))(
                0, 0, width, height, 0x1908, 0x1401, p);
        }

        hud.SetFont(null);
        int lit = 0;
        byte[] upright = new byte[pixels.Length];
        for (int row = 0; row < height; row++)
        {
            pixels.AsSpan((height - 1 - row) * width * 4, width * 4).CopyTo(upright.AsSpan(row * width * 4));
        }

        for (int i = 0; i < upright.Length; i += 4)
        {
            lit += upright[i] > 128 ? 1 : 0;
            upright[i + 3] = 255;
        }

        string output = Path.Combine("artifacts", "sessions", "fonts");
        Directory.CreateDirectory(output);
        using FileStream stream = File.Create(Path.Combine(output, "hud.png"));
        Png.Write(stream, width, height, upright);
        Assert.True(lit > 2000 && lit < width * height / 3, $"{lit} lit pixels");
        Assert.Equal(0u, ((delegate* unmanaged<uint>)window.GetProcAddress("glGetError"))());
    }
}

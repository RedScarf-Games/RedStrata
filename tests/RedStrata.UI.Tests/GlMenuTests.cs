using System;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Render.GL;
using RedStrata.Testing;

namespace RedStrata.UI.Tests;

/// <summary>A menu on a real OpenGL.</summary>
public sealed unsafe class GlMenuTests
{
    private const int Width = 640;
    private const int Height = 480;

    [Test(Category = "gl")]
    public void AMenuLooksRightInBothFonts()
    {
        using IGameWindow window = Win32GameWindow.Create(new GameWindowOptions { Title = "RedStrata UI test", Width = Width, Height = Height, Hidden = true });
        Assert.Equal((Width, Height), (window.Width, window.Height));
        var gl = new GlApi(window.GetProcAddress);
        using var hud = new HudRenderer(gl);
        using var fonts = new Win32FontRasterizer();
        var ui = new UiContext(hud);
        int[] text = new int[3];
        for (int pass = 0; pass < 3; pass++)
        {
            // The built-in font, a smooth one, and a family that does not exist.
            hud.SetFont(pass == 0 ? null : fonts, pass == 2 ? "No such family 7f3a" : "Segoe UI");
            byte[] pixels = Draw(window, hud, ui);
            Assert.Equal((0, 0, 0), At(pixels, 5, 470));
            Assert.Equal((0x26, 0x26, 0x30), At(pixels, 30, 400)); // Opaque panel.
            Assert.Equal((0xd9, 0xa6, 0x26), At(pixels, 45, 105)); // Primary button.
            for (int y = 300; y < 330; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    text[pass] += At(pixels, x, y).R > 128 ? 1 : 0;
                }

                Assert.Equal((0x26, 0x26, 0x30), At(pixels, 141, y)); // Behind the clip.
            }
        }

        Assert.True(text[0] > 100 && text[1] > 50, $"{text[0]} {text[1]}");
        Assert.NotEqual(text[0], text[1]);
        Assert.Equal(text[0], text[2]);
        hud.SetFont(null);
        Assert.Equal(0u, ((delegate* unmanaged<uint>)window.GetProcAddress("glGetError"))());
    }

    private static byte[] Draw(IGameWindow window, HudRenderer hud, UiContext ui)
    {
        window.PumpEvents();
        ((delegate* unmanaged<float, float, float, float, void>)window.GetProcAddress("glClearColor"))(0, 0, 0, 1);
        ((delegate* unmanaged<uint, void>)window.GetProcAddress("glClear"))(0x4000);
        string name = "Мой мир", empty = "";
        double volume = 0.4;
        ui.BeginFrame(new UiInput { X = 150, Y = 170 }, Width, Height, 0.1);
        hud.Begin(Width, Height);
        ui.Rect(20, 20, 600, 440, 0xff262630);
        ui.TextCentered("Съешь ещё этих булок", 320, 40, 32, 0, true);
        ui.Button("a", "Одиночная игра", 40, 100, 220, 40, primary: true);
        ui.Button("b", "Настройки", 40, 150, 220, 40);
        ui.Button("c", "Выход — № 5°", 40, 200, 220, 40, enabled: false);
        ui.Slider("s", "Громкость", ref volume, 0, 1, 40, 250, 220);
        ui.Clip(0, 300, 140, 30);
        ui.Text("«Обрезанный текст…»", 40, 306);
        ui.Unclip();
        ui.TextField("t", ref name, 20, 40, 350, 220);
        ui.TextField("u", ref empty, 20, 300, 350, 220, "Адрес сервера");
        ui.TextWrapped("Широкая электрификация южных губерний даст мощный толчок подъёму сельского хозяйства. The quick brown fox jumps.",
            300, 100, 300);
        ui.Tooltip("Ёлка: подсказка");
        ui.EndFrame();
        hud.End();
        byte[] pixels = new byte[Width * Height * 4];
        fixed (byte* p = pixels)
        {
            ((delegate* unmanaged<int, int, int, int, uint, uint, void*, void>)window.GetProcAddress("glReadPixels"))(
                0, 0, Width, Height, 0x1908, 0x1401, p);
        }

        return pixels;
    }

    private static (int R, int G, int B) At(byte[] pixels, int x, int y)
    {
        int at = (((Height - 1 - y) * Width) + x) * 4;
        return (pixels[at], pixels[at + 1], pixels[at + 2]);
    }
}

using System;
using RedStrata.Core.Diagnostics;
using RedStrata.Platform;
using RedStrata.Render.GL;

namespace RedStrata.App;

/// <summary>The renderers every game gets.</summary>
internal sealed class AppGraphics : IDisposable
{
    private IFontRasterizer? _fonts;

    private AppGraphics(GlApi gl)
    {
        Gl = gl;
        Renderer = new VoxelRenderer(gl);
        try
        {
            Hud = new HudRenderer(gl);
        }
        catch
        {
            Renderer.Dispose();
            throw;
        }
    }

    public GlApi Gl { get; }

    public VoxelRenderer Renderer { get; }

    public HudRenderer Hud { get; }

    public static AppGraphics Create(IGameWindow window) => new(new GlApi(window.GetProcAddress));

    /// <summary>Gives the HUD the system font. Without one, or if it fails, the built-in font stays.</summary>
    public void UseSystemFont(Func<IFontRasterizer?>? create, Logger log)
    {
        try
        {
            _fonts = create?.Invoke();
        }
        catch (Exception e)
        {
            log.Warn("The system fonts are not available, so the built-in font is used.", e);
        }

        if (_fonts is not null)
        {
            Hud.SetFont(_fonts);
        }
    }

    public void Dispose()
    {
        try
        {
            Hud.Dispose();
        }
        finally
        {
            try
            {
                Renderer.Dispose();
            }
            finally
            {
                _fonts?.Dispose();
            }
        }
    }
}

using System;
using Delve.Game;
using RedStrata.UI;

namespace Delve;

/// <summary>Settings sliders and toggles. Done (or Escape) applies and closes.</summary>
internal sealed class SettingsScreen : IScreen
{
    private readonly IAppActions _app;
    private readonly ScreenStack _stack;
    private int _degrees;
    private int _chunks;
    private string _degreesText = "";
    private string _chunksText = "";

    public SettingsScreen(IAppActions app, ScreenStack stack)
    {
        _app = app;
        _stack = stack;
    }

    public bool PausesGame => true;

    public void Update(UiContext ui, double dt)
    {
    }

    /// <summary>Settings are saved however the screen closes.</summary>
    public void OnClosed() => _app.ApplySettings();

    public void Draw(UiContext ui)
    {
        DelveSettings s = _app.Settings;
        float cx = ui.Width * 0.5f;

        // One column for the mouse. A phone is wide and low, and a finger that scrolls would move the sliders, so there are two.
        bool touch = ui.Touch;
        const float gap = 24;
        int columns = touch ? 2 : 1;
        float w = Math.Min(400, (ui.Width - 16 - gap * (columns + 1)) / columns);
        float panelW = columns * (w + gap) + gap, panelH = touch ? 380 : 560;
        float left = cx - panelW * 0.5f, top = touch ? Math.Max(0, (ui.Height - panelH) * 0.5f) : 20;
        ui.Shade(0xa6000000);
        ui.Panel(left, top, panelW, panelH);
        DelveUi.LabelCentered(ui, "SETTINGS", cx, top + 14, DelveUi.HeadingSize, DelveUi.Gold);

        // New strings only when a number changes.
        int degrees = (int)Math.Round(s.FovDegrees);
        if (degrees != _degrees)
        {
            _degrees = degrees;
            _degreesText = degrees.ToString() + "°";
        }

        if (s.RenderDistanceChunks != _chunks)
        {
            _chunks = s.RenderDistanceChunks;
            _chunksText = _chunks.ToString() + " chunks";
        }

        float x = left + gap, right = touch ? x + w + gap : x;
        float y = top + 70;
        float step = touch ? 72 : 52, half = touch ? 0 : step; // From a slider to the one on its right, or below it.

        double v = s.MouseSensitivity;
        if (ui.Slider("set_sens", touch ? "Look speed" : "Mouse sensitivity", ref v, 0.0005, 0.008, x, y, w))
        {
            s.MouseSensitivity = v;
        }

        y += half;
        v = s.FovDegrees;
        if (ui.Slider("set_fov", "Field of view", ref v, 50, 110, right, y, w, _degreesText))
        {
            s.FovDegrees = v;
        }

        y += step;
        v = s.MasterVolume;
        if (ui.Slider("set_master", "Master volume", ref v, 0, 1, x, y, w))
        {
            s.MasterVolume = v;
        }

        y += half;
        v = s.MusicVolume;
        if (ui.Slider("set_music", "Music volume", ref v, 0, 1, right, y, w))
        {
            s.MusicVolume = v;
        }

        y += step;
        v = s.SfxVolume;
        if (ui.Slider("set_sfx", "SFX volume", ref v, 0, 1, x, y, w))
        {
            s.SfxVolume = v;
        }

        y += half;
        v = s.RenderDistanceChunks;
        if (ui.Slider("set_dist", "Render distance", ref v, DelveSettings.MinRenderDistance, DelveSettings.MaxRenderDistance, right, y, w, _chunksText))
        {
            s.RenderDistanceChunks = (int)Math.Round(v);
        }

        y += step;
        float bh = DelveUi.ButtonHeight(ui);
        if (ui.Button("set_fps", s.ShowFps ? "Show FPS: ON" : "Show FPS: OFF", x, y, w, bh))
        {
            s.ShowFps = !s.ShowFps;
        }

        y += touch ? 0 : bh + 14;
        if (ui.Button("set_done", "Done", right, y, w, bh))
        {
            _stack.Pop();
        }
    }
}

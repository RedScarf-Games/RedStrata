using System;
using System.Diagnostics;
using Delve.Game;
using RedStrata.Core.Mathematics;
using RedStrata.Render.GL;

namespace Delve;

/// <summary>Frame rendering: sky, world, entities, HUD and screens.</summary>
public sealed partial class DelveApp
{
    private const double SurfaceY = 40.0;

    protected override void OnDraw()
    {
        int w = Window.Width;
        int h = Window.Height;
        double fov = _settings.FovDegrees * Math.PI / 180.0;
        if (_game is not { } game || _appearance == null || _entityDrawer == null)
        {
            Renderer.BeginFrame(new Camera(default, 0, 0, fov, w, h), new RenderEnvironment(0.55f, 0.75f, 0.95f, 1f, 2f, 1f));
            Hud.Begin(w, h);
            _stack.Draw(_ui);
            _ui.EndFrame();
            Hud.End();
            return;
        }

        PlayerView pv = game.Player;
        double daylight = game.Clock.Daylight;
        RenderEnvironment env = ComputeEnvironment(pv.Eye.Y, daylight, game.Columns.Radius, (float)Elapsed);
        var cam = new Camera(pv.Eye, _yaw, _pitch, fov, w, h);
        Renderer.BeginFrame(cam, env);
        if (pv.Eye.Y >= SurfaceY - 8.0)
        {
            // Noon is TimeOfDay 0.475 (middle of the full-day band); the sky wants noon at angle 0.25.
            double sunAngle = game.Clock.TimeOfDay - 0.225;
            sunAngle -= Math.Floor(sunAngle);
            _sky.Draw(in cam, in env, sunAngle, _atlas, _appearance.UiLayer("ui/sun"), _appearance.UiLayer("ui/moon"));
        }

        _lastStats = Renderer.Render(cam, env, clear: false);

        TargetInfo target = game.Target;
        if (target.Valid)
        {
            Renderer.DrawBlockOutline(cam, target.Cell.X, target.Cell.Y, target.Cell.Z);
            double progress = game.DigProgress;
            if (progress > 0)
            {
                int stage = Math.Clamp((int)(progress * 10), 0, 9);
                Renderer.DrawBlockOverlay(cam, target.Cell.X, target.Cell.Y, target.Cell.Z, _appearance.CrackLayer(stage), 0.8f);
            }
        }

        int mobCount = game.CopyMobs(_mobs);
        int dropCount = game.CopyDrops(_drops);
        _entityDrawer.Draw(_entities, in cam, in env, _atlas,
            new ReadOnlySpan<MobView>(_mobs, 0, mobCount), new ReadOnlySpan<DropView>(_drops, 0, dropCount), daylight);

        Hud.Begin(w, h);
        _overlay.Warning = game.LastSave.Ok ? null : "The world could not be saved";
        _overlay.Draw(_ui, game, in pv, !_stack.IsOpen, _showDebug, _settings.ShowFps, _fps, _lastStats.Sections, _lastStats.Quads);
        DrawTouch();
        _stack.Draw(_ui);
        if (_stack.Top is PauseScreen) _overlay.DrawWarning(_ui);
        _ui.EndFrame();
        Hud.End();
        _work = Stopwatch.GetElapsedTime(_frameStart).TotalSeconds;
    }

    private static RenderEnvironment ComputeEnvironment(double eyeY, double daylight, int renderDistance, float time)
    {
        // f = 1 at and above the surface (y >= 40), 0 at bedrock depth (y <= 0).
        float f = (float)Math.Clamp(eyeY / SurfaceY, 0.0, 1.0);
        float d = (float)Math.Clamp(daylight, 0.0, 1.0);

        float skyR = Lerp(0.02f, 0.55f, d);
        float skyG = Lerp(0.03f, 0.75f, d);
        float skyB = Lerp(0.08f, 0.95f, d);
        skyR = Lerp(0.03f, skyR, f);
        skyG = Lerp(0.03f, skyG, f);
        skyB = Lerp(0.05f, skyB, f);

        float surfaceEnd = renderDistance * 16f - 8f;
        float fogEnd = Lerp(Math.Min(48f, surfaceEnd), surfaceEnd, f);
        float fogStart = fogEnd * 0.5f;
        return new RenderEnvironment(skyR, skyG, skyB, fogStart, fogEnd, d,
            BlockR: 1.0f, BlockG: 0.82f, BlockB: 0.55f, MinLight: 0.03f, Time: time);
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
}

using System;
using RedStrata.Core.Mathematics;

namespace RedStrata.Render.GL;

public sealed unsafe partial class VoxelRenderer
{
    private const float TranslucentAlpha = 1f;
    private const double Half = VoxelSectionKey.Size / 2.0;
    // Slopes end up to 1 m and a few 1/256 m above and below their section, see SmoothLand and VertexFormat.md; the rest is spare.
    private const float SurfaceMargin = 1.25f;
    private double[] _sortKeys = new double[64];
    private VoxelSection[] _sortItems = new VoxelSection[64];

    /// <summary>
    /// Sets the viewport and clears colour (to the sky colour) and depth of the bound framebuffer, the window or a <see cref="RenderTarget"/>.
    /// For passes that belong behind the sections: BeginFrame, a sky or far terrain, then <see cref="Render"/> with clear: false.
    /// Depth test and depth writes are on, back faces are culled and blending is off afterwards.
    /// </summary>
    public void BeginFrame(in Camera cam, in RenderEnvironment env)
    {
        SetPassState(cam); // First, because a clear skips the depth while depth writes are off.
        _gl.ClearColor(env.SkyR, env.SkyG, env.SkyB, 1f);
        _gl.Clear(GlConst.ColorBufferBit | GlConst.DepthBufferBit);
    }

    /// <summary>Draws all resident sections: opaque cubes, surface lists, then translucent sections back to front.</summary>
    /// <param name="cam">Viewer and viewport size.</param>
    /// <param name="env">Sky colour, fog and light.</param>
    /// <param name="clear">Starts with <see cref="BeginFrame"/>. False keeps the colour and depth that are already drawn.</param>
    /// <returns>Counts of list draws, quads drawn and resident sections.</returns>
    public RenderStats Render(in Camera cam, in RenderEnvironment env, bool clear = true)
    {
        if (clear)
        {
            BeginFrame(cam, env);
        }
        else
        {
            SetPassState(cam);
        }

        Mat4 view = CameraMatrices.View(cam);
        Mat4 proj = CameraMatrices.Projection(cam);
        Frustum frustum = Frustum.FromViewProjection(Mat4.Multiply(proj, view));

        UseLit(_voxel, cam, env, view, proj);
        _gl.Uniform1f(_voxel.Uniform("uAlpha"), 1f);
        _gl.Uniform1f(_voxel.Uniform("uOverlap"), CameraMatrices.Overlap(cam, _overlap));

        int draws = 0;
        int quads = 0;
        bool surfaces = false;
        int offset = _voxel.Uniform("uOffset");
        foreach (VoxelSection s in _sections.Values)
        {
            surfaces |= s.Surface.Quads != 0;
            if (s.Opaque.Quads == 0 || !InView(s.Key, cam.Eye, frustum, out float ox, out float oy, out float oz))
            {
                continue;
            }
            _gl.Uniform3f(offset, ox, oy, oz);
            s.Opaque.Draw(_gl);
            draws++;
            quads += s.Opaque.Quads;
        }

        if (surfaces)
        {
            // Only land with layered materials pays for the second program.
            ShaderProgram surface = UseSurface(cam, env, view, proj);
            int surfaceOffset = surface.Uniform("rsOffset");
            int surfaceWorld = surface.Uniform("rsWorld");
            foreach (VoxelSection s in _sections.Values)
            {
                if (s.Surface.Quads == 0 || !InView(s.Key, cam.Eye, frustum, out float ox, out float oy, out float oz, SurfaceMargin))
                {
                    continue;
                }
                _gl.Uniform3f(surfaceOffset, ox, oy, oz);
                // 64 sections are 1024 m, so no quad crosses the place where the position in the world starts again.
                _gl.Uniform3f(surfaceWorld, (s.Key.Cx & 63) * 16, (s.Key.Sy & 63) * 16, (s.Key.Cz & 63) * 16);
                s.Surface.Draw(_gl);
                draws++;
                quads += s.Surface.Quads;
            }
            // The material has its own textures on the units.
            BindAtlas(_atlas);
            _voxel.Use();
        }

        int n = CollectTranslucent(cam, frustum);
        _gl.Enable(GlConst.Blend);
        _gl.BlendFunc(GlConst.SrcAlpha, GlConst.OneMinusSrcAlpha);
        _gl.DepthMask(0);
        _gl.Uniform1f(_voxel.Uniform("uAlpha"), TranslucentAlpha); // texture alpha scaled; 1 keeps water as authored
        _gl.Uniform1f(_voxel.Uniform("uOverlap"), 0f); // the pixels of an overlap would be blended twice
        for (int i = 0; i < n; i++)
        {
            VoxelSection s = _sortItems[i];
            s.Key.Offset(cam.Eye, out float ox, out float oy, out float oz);
            _gl.Uniform3f(offset, ox, oy, oz);
            s.Translucent.Draw(_gl);
            draws++;
            quads += s.Translucent.Quads;
        }
        _gl.DepthMask(1);
        _gl.Disable(GlConst.Blend);

        return new RenderStats(draws, quads, _sections.Count);
    }

    /// <summary>Draws a dark wireframe box around block (x, y, z).</summary>
    public void DrawBlockOutline(in Camera cam, int x, int y, int z)
    {
        _outline.Use();
        SetMatrix(_outline.Uniform("uView"), CameraMatrices.View(cam));
        SetMatrix(_outline.Uniform("uProj"), CameraMatrices.Projection(cam));
        _gl.Uniform3f(_outline.Uniform("uOffset"),
            (float)(x - cam.Eye.X), (float)(y - cam.Eye.Y), (float)(z - cam.Eye.Z));
        _gl.Uniform4f(_outline.Uniform("uColor"), 0.05f, 0.05f, 0.05f, 0.9f);
        _gl.BindVertexArray(_outlineVao);
        _gl.DrawArrays(GlConst.Lines, 0, 24);
        _gl.BindVertexArray(0);
    }

    /// <summary>Draws a slightly inflated textured cube around block (x, y, z) using atlas <paramref name="layer"/>, e.g. crack stages.</summary>
    public void DrawBlockOverlay(in Camera cam, int x, int y, int z, int layer, float alpha)
    {
        _overlay.Use();
        SetMatrix(_overlay.Uniform("uView"), CameraMatrices.View(cam));
        SetMatrix(_overlay.Uniform("uProj"), CameraMatrices.Projection(cam));
        _gl.Uniform3f(_overlay.Uniform("uOffset"),
            (float)(x - cam.Eye.X), (float)(y - cam.Eye.Y), (float)(z - cam.Eye.Z));
        _gl.Uniform1f(_overlay.Uniform("uLayer"), layer);
        _gl.Uniform1f(_overlay.Uniform("uAlpha"), alpha);
        BindAtlas(_atlas);
        _gl.Uniform1i(_overlay.Uniform("uAtlas"), 0);
        _gl.Enable(GlConst.DepthTest);
        _gl.DepthFunc(GlConst.LEqual);
        _gl.Disable(GlConst.CullFace);
        _gl.Enable(GlConst.Blend);
        _gl.BlendFunc(GlConst.SrcAlpha, GlConst.OneMinusSrcAlpha);
        _gl.DepthMask(0);
        _gl.Enable(GlConst.PolygonOffsetFill);
        _gl.PolygonOffset(-1f, -1f);
        _gl.BindVertexArray(_overlayVao);
        _gl.DrawArrays(GlConst.Triangles, 0, 36);
        _gl.BindVertexArray(0);
        _gl.Disable(GlConst.PolygonOffsetFill);
        _gl.DepthMask(1);
        _gl.Disable(GlConst.Blend);
        _gl.Enable(GlConst.CullFace);
        _gl.DepthFunc(GlConst.Less);
    }

    /// <summary>Selects a program of lit section geometry and sets what the whole pass shares.</summary>
    private void UseLit(ShaderProgram program, in Camera cam, in RenderEnvironment env, in Mat4 view, in Mat4 proj)
    {
        program.Use();
        SetMatrix(program.Uniform("uView"), view);
        SetMatrix(program.Uniform("uProj"), proj);
        _gl.Uniform3f(program.Uniform("uSky"), env.SkyR, env.SkyG, env.SkyB);
        _gl.Uniform1f(program.Uniform("uFogStart"), env.FogStart);
        _gl.Uniform1f(program.Uniform("uFogEnd"), env.FogEnd);
        CameraMatrices.Fog(cam, env.FogFromFocus, out float fogX, out float fogZ, out float fogScale, out float fogMode);
        _gl.Uniform4f(program.Uniform("uFog"), fogX, fogZ, fogScale, fogMode);
        _gl.Uniform1f(program.Uniform("uDaylight"), env.Daylight);
        _gl.Uniform3f(program.Uniform("uBlockColor"), env.BlockR, env.BlockG, env.BlockB);
        _gl.Uniform1f(program.Uniform("uMinLight"), env.MinLight);
        BindAtlas(_atlas);
        _gl.Uniform1i(program.Uniform("uAtlas"), 0);
        fixed (float* tint = _tint)
        {
            _gl.Uniform3fv(program.Uniform("uTint[0]"), VoxelShaders.TintCount, tint);
        }
    }

    private ShaderProgram UseSurface(in Camera cam, in RenderEnvironment env, in Mat4 view, in Mat4 proj)
    {
        // The default is missing only if the sections came while the game's material was set and it was taken away since.
        SurfaceMaterial material = _surfaceMaterial ?? (_defaultSurface ??= SurfaceMaterial.RendererDefault(_gl));
        ShaderProgram program = material.UseLand(OrWhite(_atlas));
        SurfaceMaterial.SetFrame(_gl, program, cam, env, view, proj);
        fixed (float* tint = _tint)
        {
            _gl.Uniform3fv(program.Uniform("rsPalette[0]"), VoxelShaders.TintCount, tint);
        }
        return program;
    }

    private void SetPassState(in Camera cam)
    {
        _gl.Viewport(0, 0, cam.Width, cam.Height);
        _gl.Enable(GlConst.DepthTest);
        _gl.DepthFunc(GlConst.Less);
        _gl.DepthMask(1);
        _gl.Enable(GlConst.CullFace);
        _gl.CullFace(GlConst.Back);
        _gl.Disable(GlConst.Blend);
    }

    /// <summary>The section, with <paramref name="margin"/> metres above and below it, is in the picture.</summary>
    private static bool InView(VoxelSectionKey key, Double3 eye, in Frustum f,
        out float ox, out float oy, out float oz, float margin = 0f)
    {
        key.Offset(eye, out ox, out oy, out oz);
        float s = VoxelSectionKey.Size;
        return f.IntersectsBox(ox, oy - margin, oz, ox + s, oy + s + margin, oz + s);
    }

    private int CollectTranslucent(in Camera cam, in Frustum f)
    {
        Double3 eye = cam.Eye;
        // A parallel view sorts by depth along its one direction, not by the distance from the eye.
        bool parallel = cam.OrthoHeight > 0;
        Double3 forward = default;
        if (parallel)
        {
            // Not ScreenRay, which refuses an empty viewport.
            (double sinYaw, double cosYaw) = Math.SinCos(cam.Yaw);
            (double sinPitch, double cosPitch) = Math.SinCos(cam.Pitch);
            forward = new Double3(sinYaw * cosPitch, sinPitch, cosYaw * cosPitch);
        }

        int n = 0;
        foreach (VoxelSection s in _sections.Values)
        {
            if (s.Translucent.Quads == 0 || !InView(s.Key, eye, f, out _, out _, out _))
            {
                continue;
            }
            Double3 o = s.Key.Origin;
            double dx = o.X + Half - eye.X;
            double dy = o.Y + Half - eye.Y;
            double dz = o.Z + Half - eye.Z;
            if (n == _sortItems.Length)
            {
                Array.Resize(ref _sortItems, n * 2);
                Array.Resize(ref _sortKeys, n * 2);
            }
            // Ascending sort on the negated key gives farthest first.
            _sortKeys[n] = parallel
                ? -((dx * forward.X) + (dy * forward.Y) + (dz * forward.Z))
                : -(dx * dx + dy * dy + dz * dz);
            _sortItems[n] = s;
            n++;
        }
        Array.Sort(_sortKeys, _sortItems, 0, n);
        return n;
    }

    private void SetMatrix(int loc, in Mat4 m)
    {
        Mat4 copy = m;
        _gl.UniformMatrix4fv(loc, 1, 0, (float*)&copy);
    }
}

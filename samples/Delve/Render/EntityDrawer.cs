using System;
using Delve.Assets;
using Delve.Game;
using RedStrata.Render.GL;

namespace Delve.Render;

/// <summary>Draws mobs and item drops through the cuboid entity renderer.</summary>
internal sealed class EntityDrawer
{
    private const float LightFloor = 0.08f;
    private const double DropLift = 0.12;
    private const double BobAmplitude = 0.06;

    private readonly MobModels _mobs;
    private readonly BlockAppearance _appearance;
    private readonly CuboidModel?[] _dropModels = new CuboidModel?[DelveAtlas.Layers.Length];
    private readonly float[] _pitches = new float[CuboidModel.MaxParts];

    /// <summary>Creates the drawer.</summary>
    public EntityDrawer(MobModels mobs, BlockAppearance appearance)
    {
        _mobs = mobs ?? throw new ArgumentNullException(nameof(mobs));
        _appearance = appearance ?? throw new ArgumentNullException(nameof(appearance));
    }

    /// <summary>Queues and flushes all mobs and drops for the frame.</summary>
    public void Draw(EntityRenderer r, in Camera cam, in RenderEnvironment env, GlTextureArray atlas,
        ReadOnlySpan<MobView> mobs, ReadOnlySpan<DropView> drops, double daylight)
    {
        r.Begin(cam, env, atlas);
        for (int i = 0; i < mobs.Length; i++)
        {
            ref readonly MobView m = ref mobs[i];
            CuboidModel model = _mobs.Model(m.Kind);
            Span<float> pitch = _pitches.AsSpan(0, model.PartCount);
            _mobs.Pitches(m.Kind, m.WalkPhase, pitch);
            var pose = new CuboidPose(m.Feet.X, m.Feet.Y, m.Feet.Z, m.Yaw, 1f, LightOf(m.Light, daylight), (float)m.HurtFlash);
            r.Draw(model, pose, pitch);
        }
        for (int i = 0; i < drops.Length; i++)
        {
            ref readonly DropView d = ref drops[i];
            CuboidModel model = DropModel(_appearance.ItemIcon(d.Item));
            double bob = Math.Sin(d.Spin * 2.0) * BobAmplitude;
            var pose = new CuboidPose(d.Position.X, d.Position.Y + DropLift + bob, d.Position.Z, d.Spin, 1f, LightOf(d.Light, daylight), 0f);
            r.Draw(model, pose, ReadOnlySpan<float>.Empty);
        }
        r.End();
    }

    private static float LightOf(byte packed, double daylight)
    {
        float sky = (packed & 15) / 15f * (float)Math.Clamp(daylight, 0.0, 1.0);
        float block = (packed >> 4) / 15f;
        return Math.Max(LightFloor, Math.Max(sky, block));
    }

    private CuboidModel DropModel(ushort layer)
    {
        CuboidModel? model = _dropModels[layer];
        if (model is null)
        {
            var faces = new CuboidFaceLayers(layer, layer, layer, layer, layer, layer);
            model = new CuboidModel(new[]
            {
                new CuboidPart(4, 4, 4, 0, 2, 0, -2, 0, -2, faces, -1),
            });
            _dropModels[layer] = model;
        }
        return model;
    }
}

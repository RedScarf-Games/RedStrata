using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using RedStrata.App;
using RedStrata.Assets;
using RedStrata.Core.Mathematics;
using RedStrata.Render.GL;

namespace Terraces;

/// <summary>Draws what stands on the ground: the buildings, the one that the player is about to build or remove, trees, stones and outlines.</summary>
public sealed class VillageLook : IDisposable
{
    private const uint Allowed = 0x80FF90, Refused = 0xFF6050;
    private readonly IVillage _village;
    private readonly Scenery _scenery;
    private readonly MeshRenderer _meshes;
    private readonly LineRenderer _lines;
    private readonly GpuModel _tree, _stone;
    private readonly GpuModel[] _models = new GpuModel[BuildingKind.All.Length];
    private readonly List<Building>[] _buildings = new List<Building>[BuildingKind.All.Length];
    private readonly List<MeshInstance> _instances = [];
    private readonly List<Double3> _outline = [];
    private readonly Func<int, int, double?> _heightOf;

    /// <summary>The building under the pointer: a plan, or one to remove.</summary>
    private (Building Building, uint Color)? _marked;

    public VillageLook(GlApi gl, IVillage village, AssetPack pack)
    {
        _village = village;
        _scenery = new Scenery(village);
        _meshes = new MeshRenderer(gl);
        _lines = new LineRenderer(gl);
        _heightOf = (x, z) => village.Voxels.TryGetSurface(x, z, out Fixed top, out _) ? top.Metres : null;
        _tree = Load("models/tree.glb");
        _stone = Load("models/stone.glb");
        for (int i = 0; i < _models.Length; i++)
        {
            _models[i] = Load(BuildingKind.All[i].Model);
            _buildings[i] = [];
        }

        GpuModel Load(string name) => new(gl, pack.LoadMesh(name), _meshes);
    }

    /// <summary>Shows a plan in green or red.</summary>
    public void ShowPlan(in Building plan, bool allowed) => _marked = (plan, allowed ? Allowed : Refused);

    /// <summary>Shows a standing building in red.</summary>
    public void ShowRemoval(in Building building) => _marked = (building, Refused);

    public void HideMark() => _marked = null;

    /// <summary>Call it before the ground is drawn.</summary>
    /// <param name="radius">Metres around the focus with trees and stones.</param>
    public void Draw(in Camera camera, in RenderEnvironment environment, Double3 focus, int radius)
    {
        _scenery.Update(focus, radius);
        foreach (List<Building> list in _buildings) list.Clear();
        _village.Buildings.Collect(_buildings);

        _meshes.Begin(camera, environment);
        _tree.Draw(_meshes, _scenery.Trees);
        _stone.Draw(_meshes, _scenery.Stones);
        for (int kind = 0; kind < _models.Length; kind++)
        {
            _instances.Clear();
            foreach (Building building in _buildings[kind])
            {
                if (_marked?.Building != building) _instances.Add(new MeshInstance(building.Position, building.Yaw));
            }

            if (_marked is { } marked && marked.Building.Kind == kind)
            {
                _instances.Add(new MeshInstance(marked.Building.Position, marked.Building.Yaw, Tint: marked.Color));
            }

            _models[kind].Draw(_meshes, CollectionsMarshal.AsSpan(_instances));
        }
    }

    /// <summary>Call it after the ground is drawn.</summary>
    public void DrawOutline(in Camera camera, Brush? brush)
    {
        if (brush is { } b && _village.Voxels.Materials.HasSmooth)
        {
            _outline.Clear();
            Heights.AddOutline(_village.Voxels, b, _outline);
            _lines.Draw(camera, CollectionsMarshal.AsSpan(_outline), 0xFFFFFF);
        }
        else if (brush is { } steps)
        {
            _lines.DrawOutline(camera, steps.X, steps.Z, steps.Size, steps.Size, _heightOf, 0xFFFFFF);
        }
        else if (_marked is { } m) _lines.DrawOutline(camera, m.Building.X, m.Building.Z, m.Building.Width, m.Building.Depth, m.Building.Level.Metres, m.Color);
    }

    public void Dispose()
    {
        foreach (GpuModel model in _models) model.Dispose();
        _stone.Dispose();
        _tree.Dispose();
        _lines.Dispose();
        _meshes.Dispose();
    }
}

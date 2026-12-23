using System;
using RedStrata.App;
using RedStrata.Core.Mathematics;
using RedStrata.Gameplay;
using RedStrata.Render.GL;

namespace Terraces;

// The tools: what a click and a drag do, and what the player sees before that.
public partial class TerracesApp
{
    private Tool _tool = Tool.Raise;
    private Source _source = Source.Spring;
    private int _size = 5, _roadWidth = 3, _kind, _turns;

    /// <summary>The brush to show, the height of the ground under the pointer and the depth of the water there.</summary>
    private Brush? _brush;
    private Fixed? _height;
    private int _depth;

    /// <summary>The level plane on which a stroke goes on, and the last column of the stroke.</summary>
    private double _strokeY;
    private Int3 _strokeAt;

    /// <summary>Why the last building was refused, and until when to tell it. A finger hides the plan, so it is told after the tap too.</summary>
    private Refusal _refusal;
    private double _refusalEnds;

    private bool UsesWidth => _tool is Tool.Road or Tool.Remove;

    private int BrushSize => _tool == Tool.Water ? 1 : UsesWidth ? _roadWidth : _size;

    private void Choose(Tool tool)
    {
        if (tool == Tool.Water && !_village.HasWater) return;
        _village.End();
        _tool = tool;
    }

    /// <summary>Changes the size of the brush, or what the tool makes.</summary>
    private void Resize(int by)
    {
        if (_tool == Tool.Build) _kind = MathX.FloorMod(_kind + by, BuildingKind.All.Length);
        else if (_tool == Tool.Water) _source = _source == Source.Spring ? Source.Drain : Source.Spring;
        else if (UsesWidth) _roadWidth = Math.Clamp(_roadWidth + by, 1, Brush.MaxSize);
        else _size = Math.Clamp(_size + by, 1, Brush.MaxSize);
    }

    private void HideTool()
    {
        _brush = null;
        _height = null;
        _depth = 0;
        _ground.HideBrush();
        _objects.HideMark();
        if (Elapsed > _refusalEnds) _refusal = Refusal.None;
    }

    /// <summary>
    /// A click works once, a drag goes on. Nothing happens when the button or the finger goes down: that may be the first finger of two.
    /// </summary>
    private void UseTool()
    {
        PointerState pointer = Input.Pointer;
        if (_village.Level is not null && !pointer.Dragged) _village.End();
        if (pointer.Over != PointerOver.World || Window.Width <= 0 || Window.Height <= 0) return;

        Camera camera = _camera.ToCamera(Window.Width, Window.Height);
        if (_village.Level is { } level) GoOn(camera, pointer, level);
        else if (_tool == Tool.Build) AimBuilding(camera, pointer);
        else if ((pointer.Clicked || (pointer.Dragged && _tool != Tool.Water)) && TryPick(camera, pointer.StartX, pointer.StartY, out PickHit start)) Start(pointer, start);
        else Aim(camera, pointer.X, pointer.Y);
    }

    private void Start(in PointerState pointer, in PickHit hit)
    {
        if (_village.Buildings.TryGet(hit, out Building building))
        {
            if (_tool == Tool.Remove && pointer.Clicked) _village.Remove(building);
            return;
        }

        Int3 at = hit.Land.Cell;
        if (_tool == Tool.Water)
        {
            _village.Place(_source, at.X, at.Z);
            return;
        }

        _village.Begin(_tool, at.X, at.Z, BrushSize);
        (_strokeY, _strokeAt) = (hit.Point.Y, at);
        if (pointer.Clicked) _village.End();
        else if (_village.Level is { } level) ShowBrush(at, level);
    }

    /// <summary>
    /// The next part of a stroke. Digging changes the land under the pointer, so it goes on in the level plane where it began. A road follows
    /// the ground.
    /// </summary>
    private void GoOn(in Camera camera, in PointerState pointer, Fixed level)
    {
        if (UsesWidth)
        {
            if (TryPick(camera, pointer.X, pointer.Y, out PickHit hit)) StrokeTo(hit.Point.FloorToCell());
        }
        else if (pointer.TryGetLevel(camera, _strokeY, out Double3 point))
        {
            StrokeTo(point.FloorToCell());
        }

        ShowBrush(_strokeAt, level);
    }

    private void StrokeTo(Int3 to)
    {
        if ((to.X, to.Z) == (_strokeAt.X, _strokeAt.Z)) return;
        _village.MoveTo(to.X, to.Z);
        _strokeAt = to;
    }

    /// <summary>Shows what a click under a pixel would do, and the height there.</summary>
    private void Aim(in Camera camera, double x, double y)
    {
        if (!TryPick(camera, x, y, out PickHit hit)) return;
        if (_village.Buildings.TryGet(hit, out Building building))
        {
            if (_tool == Tool.Remove) _objects.ShowRemoval(building);
        }
        else if (_village.Voxels.TryGetSurface(hit.Land.Cell.X, hit.Land.Cell.Z, out Fixed top, out _))
        {
            ShowBrush(hit.Land.Cell, Earthworks.LevelFor(_tool, top));
            _height = _village.Voxels.Materials.HasSmooth ? Fixed.FromMetres(hit.Point.Y) : top;
            _depth = _village.Land.Water.DepthAt(hit.Land.Cell.X, hit.Land.Cell.Z);
        }
    }

    /// <summary>Shows the building under the pointer. A click or the end of a drag builds it.</summary>
    private void AimBuilding(in Camera camera, in PointerState pointer)
    {
        if (!TryPick(camera, pointer.X, pointer.Y, out PickHit hit)) return;
        Int3 at = hit.Point.FloorToCell();
        Refusal refusal = _village.Plan(_kind, at.X, at.Z, _turns, out Building plan);
        if (refusal != Refusal.NoLand)
        {
            _objects.ShowPlan(plan, refusal == Refusal.None);
            _height = plan.Level;
        }

        bool build = pointer.Clicked || (pointer.Dragged && !pointer.Down);
        if (build && refusal == Refusal.None) _village.Build(plan);
        if (refusal != Refusal.None) (_refusal, _refusalEnds) = (refusal, build ? Elapsed + 2 : Elapsed);
    }

    private void ShowBrush(Int3 at, Fixed level)
    {
        Brush brush = Brush.Around(at.X, at.Z, BrushSize);
        _brush = brush;
        _height = level;
        _ground.Show(brush, _tool, level);
    }

    private bool TryPick(in Camera camera, double x, double y, out PickHit hit)
    {
        camera.ScreenRay(x, y, out Double3 origin, out Double3 direction);
        hit = _village.Pick(origin, direction, camera.Far);
        return hit.Hit;
    }
}

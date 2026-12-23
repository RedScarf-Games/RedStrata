using System.Collections;
using System.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Render.GL;

namespace Terraces;

// What a run with --seconds shows. It has no player: on its own land it builds a small village on a slope beside a stream, turns around it, and shows it for half of the time in
// each kind of view. With --screenshot the picture at the end is the parallel view, and one beside it with "-perspective" in its name is the other.
public partial class TerracesApp
{
    private IEnumerator? _demo;

    private void ShowDemo()
    {
        _demo ??= Demo();
        _demo.MoveNext();
        _camera.Yaw = 0.6 + (Elapsed * 0.05);
        if (Window.Width <= 0 || Window.Height <= 0) return;
        Aim(_camera.ToCamera(Window.Width, Window.Height), Window.Width * 0.5, Window.Height * 0.85);
    }

    /// <summary>One frame of the demo between two yields.</summary>
    private IEnumerator Demo()
    {
        Int3 at = _camera.Focus.FloorToCell();
        (int x, int z) = (at.X, at.Z);

        if (_world is not null && _village.Buildings.IsFree(x - 30, z - 30, 60, 60)) DemoVillage(x, z); // Else it is there from the last run.
        (_camera.Distance, _camera.Pitch) = (70, -0.4); // Low enough to see the horizon.
        while (Elapsed < Launch.Seconds / 2) yield return null;

        if (Launch.ScreenshotPath is { } path)
        {
            RequestScreenshot(Path.ChangeExtension(path, null) + "-perspective" + Path.GetExtension(path));
            yield return null;
        }

        (_camera.Distance, _camera.Pitch) = (55, -0.8);
        SwitchView();
        while (true) yield return null;
    }

    /// <summary>Builds the village of the demo with its middle at a column.</summary>
    public void DemoVillage(int x, int z)
    {
        // A street with a square, houses along it, and a terrace for the barn.
        DemoStroke(Tool.Road, x - 30, z, x + 30, z, 3);
        DemoStroke(Tool.Road, x + 6, z - 26, x + 6, z, 3);
        DemoStroke(Tool.Road, x, z, x, z, 9);
        for (int i = 0; i < 4; i++) DemoStroke(Tool.Raise, x + 20, z - 14, x + 20, z - 14, 14 - (2 * i));
        DemoBuild(0, x - 20, z + 5, 2);
        DemoBuild(0, x - 10, z + 5, 2);
        DemoBuild(3, x - 27, z + 5, 1);
        DemoBuild(0, x - 14, z - 5, 0);
        DemoBuild(3, x - 22, z - 5, 0);
        DemoBuild(2, x - 2, z + 7, 2);
        DemoBuild(2, x + 5, z + 7, 2);
        DemoBuild(0, x + 1, z - 11, 1);
        DemoBuild(0, x + 1, z - 20, 1);
        DemoBuild(1, x + 16, z - 14, 3);
        DemoBuild(0, x + 14, z + 5, 2);

        // A stream that falls over steps into a pond, and out of it into the valley.
        for (int i = 0; i < 18; i++) DemoStroke(Tool.Dig, x - 34 + (3 * (i / 2)), z - 31, x - 34 + (3 * (i / 2)), z - 31, 3);
        DemoStroke(Tool.Raise, x - 2, z - 33, x - 2, z - 33, 16);
        for (int i = 0; i < 2; i++) DemoStroke(Tool.Dig, x - 2, z - 33, x - 2, z - 33, 12);
        _village.Place(Source.Spring, x - 34, z - 31);
        _village.Place(Source.Spring, x, z - 34);
    }

    private void DemoStroke(Tool tool, int fromX, int fromZ, int toX, int toZ, int size)
    {
        _village.Begin(tool, fromX, fromZ, size);
        _village.MoveTo(toX, toZ);
        _village.End();
    }

    private void DemoBuild(int kind, int x, int z, int turns)
    {
        if (_village.Plan(kind, x, z, turns, out Building plan) == Refusal.None) _village.Build(plan);
    }
}

using System;
using RedStrata.App.Touch;
using RedStrata.Core.Mathematics;
using RedStrata.Platform;
using RedStrata.Render.GL;
using RedStrata.Testing;

namespace RedStrata.App.Tests;

public sealed class OrbitCameraTests
{
    private const int Width = 1000, Height = 500;

    private static OrbitCamera Make(bool orthographic = false) => new()
    {
        Focus = new Double3(100, 20, -50), Yaw = 0.7, Pitch = -0.9, Distance = 50, Orthographic = orthographic,
    };

    /// <summary>The pixel of a point through the matrices of the renderer. Fails if the point is cut off by a clip plane.</summary>
    private static (double X, double Y) Pixel(OrbitCamera orbit, Double3 point)
    {
        Camera camera = orbit.ToCamera(Width, Height);
        Double3 p = point - camera.Eye;
        Mat4 view = CameraMatrices.View(camera), projection = CameraMatrices.Projection(camera);
        double x = (view[0] * p.X) + (view[4] * p.Y) + (view[8] * p.Z);
        double y = (view[1] * p.X) + (view[5] * p.Y) + (view[9] * p.Z);
        double z = (view[2] * p.X) + (view[6] * p.Y) + (view[10] * p.Z);
        double w = (projection[11] * z) + projection[15], depth = ((projection[10] * z) + projection[14]) / w;
        Assert.True(w > 0 && depth is > -1 and < 1, $"w {w}, depth {depth}");
        return (Width / 2.0 * (1 + (projection[0] * x / w)), Height / 2.0 * (1 - (projection[5] * y / w)));
    }

    private static void AtPixel(OrbitCamera orbit, Double3 point, double x, double y)
    {
        (double px, double py) = Pixel(orbit, point);
        Assert.Near(x, px, 0.02);
        Assert.Near(y, py, 0.02);
    }

    /// <summary>The ground at the height of the focus under a pixel, by looking for it.</summary>
    private static Double3 Ground(OrbitCamera orbit, double x, double y)
    {
        Double3 point = orbit.Focus;
        for (int i = 0; i < 60; i++)
        {
            (double px, double py) = Pixel(orbit, point);
            (double ax, double ay) = Pixel(orbit, point + new Double3(0.01, 0, 0));
            (double bx, double by) = Pixel(orbit, point + new Double3(0, 0, 0.01));
            double a = (ax - px) / 0.01, b = (bx - px) / 0.01, c = (ay - py) / 0.01, d = (by - py) / 0.01, det = (a * d) - (b * c);
            point += new Double3(((d * (x - px)) - (b * (y - py))) / det, 0, ((a * (y - py)) - (c * (x - px))) / det);
        }

        return point;
    }

    private static InputMap FreeCursor(IGameWindow window)
    {
        var input = new InputMap { CaptureMouse = false };
        input.Touch.UsePointerLayout();
        input.Attach(window, false);
        return input;
    }

    private static void Frame(OrbitCamera orbit, InputMap input, IGameWindow window, double dt = 0.016)
    {
        window.PumpEvents();
        input.BeginFrame(false);
        orbit.Control(input, Width, Height);
        orbit.Update(dt);
    }

    [Test]
    public void TheFocusIsInTheMiddle()
    {
        foreach (bool orthographic in new[] { false, true })
        {
            OrbitCamera orbit = Make(orthographic);
            AtPixel(orbit, orbit.Focus, 500, 250);
            orbit.Pitch = -Math.PI / 2; // Straight down.
            AtPixel(orbit, orbit.Focus, 500, 250);
            Camera camera = orbit.ToCamera(Width, Height);
            Assert.True(camera.Eye.Y > orbit.Focus.Y + 40);
        }

        Camera view = Make().ToCamera(Width, Height);
        Assert.Near(50, (view.Eye - new Double3(100, 20, -50)).Length, 1e-9);
    }

    [Test]
    public void TheMouseDragsTheGroundWithIt()
    {
        foreach (bool orthographic in new[] { false, true })
        {
            OrbitCamera orbit = Make(orthographic);
            var window = new FakeWindow { Width = Width, Height = Height, Cursor = (300, 150) };
            InputMap input = FreeCursor(window);
            Frame(orbit, input, window);
            window.Press(MouseButton.Middle);
            Frame(orbit, input, window);
            window.Cursor = (320, 160);
            Frame(orbit, input, window);
            Double3 held = Ground(orbit, 320, 160);
            window.Cursor = (640, 330);
            Frame(orbit, input, window);
            AtPixel(orbit, held, 640, 330); // At once, without smoothing.
            Assert.Near(20, orbit.Focus.Y, 1e-9);
        }
    }

    [Test]
    public void TheWheelZoomsTowardsThePointerAlsoOnTheWay()
    {
        foreach (bool orthographic in new[] { false, true })
        {
            OrbitCamera orbit = Make(orthographic);
            var window = new FakeWindow { Width = Width, Height = Height, Cursor = (800, 400) };
            InputMap input = FreeCursor(window);
            Frame(orbit, input, window);
            Double3 target = Ground(orbit, 800, 400);
            window.Scroll(3);
            for (int i = 0; i < 100; i++)
            {
                if (i == 3)
                {
                    window.Scroll(1); // While the first zoom is still going on.
                }

                Frame(orbit, input, window);
                AtPixel(orbit, target, 800, 400);
            }

            Assert.Near(25, orbit.Distance, 1e-9);
            AtPixel(orbit, target, 800, 400);
            window.Scroll(-400);
            Frame(orbit, input, window);
            Assert.Equal(200.0, orbit.Distance);
        }
    }

    [Test]
    public void AZoomDoesNotStopAMoveOfTheGame()
    {
        OrbitCamera orbit = Make();
        orbit.LimitDistance(50, 200);
        var window = new FakeWindow { Width = Width, Height = Height, Cursor = (500, 250) };
        InputMap input = FreeCursor(window);
        Frame(orbit, input, window);
        var unit = new Double3(200, 20, 10);
        orbit.Focus = unit;
        Frame(orbit, input, window);
        window.Scroll(1); // At the limit, so nothing zooms.
        Frame(orbit, input, window);
        Assert.Near(0, (orbit.Focus - unit).Length, 1e-5);
        window.Scroll(-4); // Twice as far, with the middle of the view as the fixed point.
        for (int i = 0; i < 200; i++)
        {
            Frame(orbit, input, window);
        }

        Assert.Equal(100.0, orbit.Distance);
        Assert.Near(0, (orbit.Focus - unit).Length, 1e-5);
        AtPixel(orbit, unit, 500, 250);
    }

    [Test]
    public void TwoFingersKeepTheGroundUnderThem()
    {
        OrbitCamera orbit = Make();
        orbit.Pitch = -Math.PI / 2; // Seen from above, both fingers can keep their point exactly.
        var window = new TouchTests.TouchWindow();
        InputMap input = FreeCursor(window);
        Frame(orbit, input, window);
        window.Down(1, 400, 200);
        window.Down(2, 600, 300);
        Frame(orbit, input, window);
        window.Move(1, 380, 230); // Turns far enough to begin.
        window.Move(2, 620, 270);
        Frame(orbit, input, window);
        window.Move(1, 350, 250);
        window.Move(2, 650, 250);
        Frame(orbit, input, window);
        Double3 first = Ground(orbit, 350, 250), second = Ground(orbit, 650, 250);
        for (int i = 1; i <= 10; i++)
        {
            window.Move(1, 350 - (i * 5), 250 + (i * 12));
            window.Move(2, 650 + (i * 10), 250 - (i * 9));
            Frame(orbit, input, window);
        }

        AtPixel(orbit, first, 300, 370);
        AtPixel(orbit, second, 750, 160);
        Assert.True(orbit.Distance < 50);
    }

    [Test]
    public void TheRightButtonTurnsAroundTheFocus()
    {
        OrbitCamera orbit = Make();
        var window = new FakeWindow { Width = Width, Height = Height, Cursor = (300, 150) };
        InputMap input = FreeCursor(window);
        window.Press(MouseButton.Right);
        Frame(orbit, input, window);
        Double3 near = orbit.Focus - (new Double3(Math.Sin(0.7), 0, Math.Cos(0.7)) * 10);
        window.Cursor = (404, 150);
        Frame(orbit, input, window);
        Assert.Near(0.7 - 0.5, orbit.Yaw, 1e-9);
        AtPixel(orbit, new Double3(100, 20, -50), 500, 250);
        Assert.True(Pixel(orbit, near).X > 550); // The near side goes with the mouse.
        window.Cursor = (404, 5000);
        Frame(orbit, input, window);
        Assert.Near(-Math.PI / 2, orbit.Pitch, 1e-12);
    }

    [Test]
    public void SmoothingDependsOnlyOnTheSumOfTheFrames()
    {
        OrbitCamera one = Make(), many = Make();
        foreach (OrbitCamera orbit in new[] { one, many })
        {
            orbit.Update(0.01);
            orbit.Focus = new Double3(0, 0, 0);
            orbit.Distance = 10;
            orbit.Yaw = 2;
            orbit.Update(0); // No time, no change.
            Assert.Near(50, (orbit.ToCamera(Width, Height).Eye - new Double3(100, 20, -50)).Length, 1e-9);
        }

        one.Update(0.1);
        for (int i = 0; i < 100; i++)
        {
            many.Update(0.001);
        }

        Camera a = one.ToCamera(Width, Height), b = many.ToCamera(Width, Height);
        Assert.Near(0, (a.Eye - b.Eye).Length, 1e-9);
        Assert.Near(a.Yaw, b.Yaw, 1e-9);
        Assert.True(a.Yaw > 1.5 && a.Yaw < 2);
        one.Snap();
        Assert.Near(10, one.ToCamera(Width, Height).Eye.Length, 1e-9);
    }

    [Test]
    public void YawGoesTheShortWay()
    {
        var orbit = new OrbitCamera { Yaw = 3 };
        orbit.Update(0.01);
        orbit.Yaw = -3;
        for (int i = 0; i < 200; i++)
        {
            orbit.Update(0.01);
            Assert.True(Math.Abs(orbit.ToCamera(Width, Height).Yaw) > 2.9);
        }

        Assert.Near(-3, orbit.Yaw, 1e-9);
    }

    [Test]
    public void LimitsHoldForEveryWayToMove()
    {
        OrbitCamera orbit = Make();
        orbit.LimitFocus(new Double3(90, 20, -60), new Double3(110, 20, -40));
        orbit.LimitDistance(30, 60);
        orbit.LimitPitch(-1, -0.5);
        orbit.Pitch = 1;
        Assert.Equal(-0.5, orbit.Pitch);
        orbit.Move(1000, 0);
        Assert.True(orbit.Focus.X is >= 90 and <= 110 && orbit.Focus.Z is >= -60 and <= -40);
        var window = new FakeWindow { Width = Width, Height = Height, Cursor = (10, 490) };
        InputMap input = FreeCursor(window);
        window.Press(MouseButton.Left);
        Frame(orbit, input, window);
        window.Cursor = (990, 5);
        Frame(orbit, input, window);
        window.Scroll(100);
        Frame(orbit, input, window);
        Assert.Equal(30.0, orbit.Distance);
        Assert.True(orbit.Focus.X is >= 90 and <= 110 && orbit.Focus.Y == 20 && orbit.Focus.Z is >= -60 and <= -40);
        orbit.LimitDistance(40, 50);
        Assert.Equal(40.0, orbit.Distance);

        Assert.Throws<ArgumentOutOfRangeException>(() => orbit.Distance = double.NaN);
        Assert.Throws<ArgumentOutOfRangeException>(() => orbit.LimitDistance(0, 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => orbit.LimitPitch(-2, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => orbit.Focus = new Double3(double.PositiveInfinity, 0, 0));
    }

    [Test]
    public void ADragNearTheHorizonStaysCalm()
    {
        OrbitCamera orbit = Make();
        orbit.LimitPitch(-1, 0.5);
        foreach (double pitch in new[] { -0.02, 0.0, 0.3 })
        {
            orbit.Pitch = pitch;
            orbit.Snap();
            Double3 before = orbit.Focus;
            var window = new FakeWindow { Width = Width, Height = Height, Cursor = (500, 100) };
            InputMap input = FreeCursor(window);
            window.Press(MouseButton.Left);
            Frame(orbit, input, window);
            window.Cursor = (560, 140);
            Frame(orbit, input, window);
            double moved = (orbit.Focus - before).Length;
            Assert.True(moved is > 1 and < 60, $"{moved}");
        }
    }

    [Test]
    public void MoveGoesAsSeenOnTheScreen()
    {
        OrbitCamera orbit = Make();
        Double3 before = orbit.Focus;
        orbit.Move(5, 0);
        Double3 right = orbit.Focus;
        orbit.Focus = before;
        orbit.Snap();
        (double x, double y) = Pixel(orbit, right);
        Assert.True(x > 510);
        Assert.Near(250, y, 0.02);
        orbit.Move(0, 5);
        Double3 ahead = orbit.Focus;
        orbit.Focus = before;
        orbit.Snap();
        (x, y) = Pixel(orbit, ahead);
        Assert.Near(500, x, 0.02);
        Assert.True(y < 240);
    }

    [Test]
    public void TheClipPlanesHoldTheGroundAndHills()
    {
        foreach (bool orthographic in new[] { false, true })
        {
            foreach (double distance in new[] { 4.0, 50, 200, 5000 })
            {
                foreach (double pitch in new[] { -Math.PI / 2, -0.9, -Math.PI / 18 })
                {
                    OrbitCamera orbit = Make(orthographic);
                    orbit.LimitDistance(1, 5000);
                    orbit.Distance = distance;
                    orbit.Pitch = pitch;
                    Camera camera = orbit.ToCamera(Width, Height);
                    Assert.Equal(orthographic ? orbit.OrthoHeight : 0, camera.OrthoHeight);
                    Assert.Near((camera.Eye - orbit.Focus).Length, camera.FocusDistance, 1e-6);
                    foreach (double y in new[] { 0.0, 250, 500 })
                    {
                        camera.ScreenRay(500, y, out Double3 origin, out Double3 direction);
                        double along = (orbit.Focus.Y - origin.Y) / direction.Y;
                        if (along > 0 && (orthographic || along < 500 + distance))
                        {
                            AtPixel(orbit, origin + (direction * along), 500, y);
                        }
                    }

                    if (orthographic)
                    {
                        Pixel(orbit, orbit.Focus + new Double3(0, 100, 0));
                    }
                }
            }
        }
    }

    [Test]
    public void ThePointerGivesARayIntoTheWorld()
    {
        foreach (bool orthographic in new[] { false, true })
        {
            OrbitCamera orbit = Make(orthographic);
            var window = new FakeWindow { Width = Width, Height = Height, Cursor = (720, 90) };
            InputMap input = FreeCursor(window);
            Frame(orbit, input, window);
            input.Pointer.Ray(orbit.ToCamera(Width, Height), out Double3 origin, out Double3 direction);
            Assert.Near(1, direction.Length, 1e-9);
            foreach (double along in new[] { 30.0, 70 })
            {
                AtPixel(orbit, origin + (direction * along), 720, 90);
            }
        }
    }

    [Test]
    public void TheOrthographicSizeIsTheDistanceInAnotherUnit()
    {
        OrbitCamera orbit = Make(orthographic: true);
        orbit.OrthoHeight = 30;
        Assert.Near(30, orbit.OrthoHeight, 1e-9);
        Assert.Near(15 / Math.Tan(orbit.FovYRadians / 2), orbit.Distance, 1e-9);
        AtPixel(orbit, orbit.Focus + new Double3(-Math.Cos(0.7) * 15, 0, Math.Sin(0.7) * 15), 750, 250);
    }

    /// <summary>Terraces of a metre that rise along x.</summary>
    private static double? Terraces(double x, double z) => Math.Floor(x);

    [Test]
    public void StepsInTheGroundDoNotShakeTheView()
    {
        const double Dt = 1.0 / 60, Speed = 4;
        OrbitCamera orbit = Make();
        orbit.GroundHeight = Terraces;
        orbit.Update(Dt);
        Assert.Equal(100.0, orbit.Focus.Y);
        double shown = Y(orbit), speed = 0, x = 100, sharpest = 0;
        Assert.Near(100, shown, 1e-9); // At once at the start.
        for (int i = 0; i < 300; i++)
        {
            x += Speed * Dt;
            orbit.Focus = new Double3(x, 0, 0);
            orbit.Update(Dt);
            double now = (Y(orbit) - shown) / Dt;
            if (i > 60) Assert.InRange(now, 2.5, 5.5); // Close to an even climb, where the ground itself jumps by 60 m/s.
            sharpest = Math.Max(sharpest, Math.Abs(now - speed));
            (shown, speed) = (Y(orbit), now);
        }

        Assert.True(sharpest < 0.8, $"The speed changes by {sharpest} m/s in a frame.");
        double end = Math.Floor(x);
        for (int i = 0; i < 120; i++)
        {
            orbit.Update(Dt);
            Assert.True(Y(orbit) <= end + 1e-3);
        }

        Assert.Near(end, Y(orbit), 1e-3);
    }

    private static double Y(OrbitCamera orbit)
    {
        Camera camera = orbit.ToCamera(Width, Height);
        return camera.Eye.Y + (Math.Sin(camera.Pitch) * camera.FocusDistance);
    }

    [Test]
    public void TheGroundIsFollowedTheSameWithAnyFrames()
    {
        double[] ends = new double[3];
        int[] frames = [1, 6, 60];
        for (int i = 0; i < frames.Length; i++)
        {
            OrbitCamera orbit = Make();
            orbit.Smoothing = i == 2 ? 0 : 0.08; // Only for the rest of the view.
            double ground = 10;
            orbit.GroundHeight = (_, _) => ground;
            orbit.Update(0.1);
            ground = 14;
            for (int n = 0; n < frames[i]; n++)
            {
                orbit.Update(0.3 / frames[i]);
            }

            ends[i] = Y(orbit);
        }

        Assert.InRange(ends[0], 11.5, 13.5);
        Assert.Near(ends[0], ends[1], 1e-9);
        Assert.Near(ends[0], ends[2], 1e-9);
    }

    [Test]
    public void LandThatIsNotLoadedKeepsTheHeight()
    {
        double? ground = null;
        OrbitCamera orbit = Make();
        orbit.GroundHeight = (_, _) => ground;
        orbit.Update(0.016);
        Assert.Near(20, Y(orbit), 1e-9);
        ground = 90; // The first land that comes is taken at once: there was nothing to see before.
        orbit.Update(0.016);
        Assert.Near(90, Y(orbit), 1e-9);
        ground = null;
        orbit.Update(0.016);
        ground = double.NaN;
        orbit.Update(0.016);
        Assert.Near(90, Y(orbit), 1e-9);
        ground = 95;
        orbit.Update(0.016);
        Assert.InRange(Y(orbit), 90, 91);
        orbit.Snap();
        Assert.Near(95, Y(orbit), 1e-9);
        orbit.LimitFocus(new Double3(-1000, 0, -1000), new Double3(1000, 50, 1000));
        orbit.Update(0.016);
        Assert.Equal(50.0, orbit.Focus.Y);
        Assert.Near(50, Y(orbit), 1e-9);
        orbit.GroundHeight = null;
        orbit.Focus = new Double3(0, 30, 0);
        orbit.Snap();
        Assert.Near(30, Y(orbit), 1e-9);
    }

    [Test]
    public void TheWheelStillZoomsTowardsThePointerOverGround()
    {
        OrbitCamera orbit = Make();
        orbit.GroundHeight = (_, _) => 33;
        orbit.Update(0.016);
        Double3 point = Ground(orbit, 700, 350);
        Assert.Near(33, point.Y, 1e-9);
        orbit.Zoom(1, 700, 350, Width, Height);
        for (int i = 0; i < 20; i++)
        {
            orbit.Update(0.016);
            AtPixel(orbit, point, 700, 350);
        }
    }

    [Test]
    public void ThePointerFindsALevelPlane()
    {
        foreach (bool orthographic in new[] { false, true })
        {
            OrbitCamera orbit = Make(orthographic);
            var pointer = new PointerState(700, 350, PointerOver.World, false, false, false);
            Camera camera = orbit.ToCamera(Width, Height);
            Assert.True(pointer.TryGetLevel(camera, 23, out Double3 point));
            Assert.Equal(23.0, point.Y);
            AtPixel(orbit, point, 700, 350);
            Assert.False(pointer.TryGetLevel(camera, camera.Eye.Y + 10, out point)); // Behind the viewer.
            Assert.Equal(default, point);
            Assert.False(pointer.TryGetLevel(camera, camera.Eye.Y - 5000, out _));
            Assert.False(pointer.TryGetLevel(orbit.ToCamera(0, 0), 23, out _));
        }

        // Level, and upwards.
        var middle = new PointerState(500, 250, PointerOver.World, false, false, false);
        Assert.False(middle.TryGetLevel(new Camera(new Double3(0, 5, 0), 0, 0, 1, Width, Height), 0, out _));
        Assert.False(middle.TryGetLevel(new Camera(new Double3(0, 5, 0), 0, 0.5, 1, Width, Height), 0, out _));
        Assert.True(middle.TryGetLevel(new Camera(new Double3(0, 5, 0), 0, -0.5, 1, Width, Height), 0, out _)); // The default clip plane.
        Assert.True(middle.TryGetLevel(new Camera(new Double3(0, 5, 0), 0, 0.5, 1, Width, Height), 9, out _));
    }

    [Test]
    public void AFrameAllocatesNothing()
    {
        OrbitCamera orbit = Make();
        orbit.GroundHeight = Terraces;
        var window = new TouchTests.TouchWindow();
        InputMap input = FreeCursor(window);
        window.Down(1, 400, 200);
        window.Down(2, 600, 300);
        Drag(5);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Drag(50);
        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);

        void Drag(int frames)
        {
            for (int i = 0; i < frames; i++)
            {
                window.Move(1, 400 - (i * 2), 200 + i);
                Frame(orbit, input, window);
            }
        }
    }
}

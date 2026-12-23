using System;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;

namespace RedStrata.Render.GL.Tests;

public sealed class CameraTests
{
    private const int Width = 1280, Height = 720;

    [Test]
    public void DefaultsGiveTheMatrixOfThePlainPerspectiveCamera()
    {
        var cam = new Camera(new Double3(1, 2, 3), 0.7, -0.4, 1.2, Width, Height);
        AssertSame(Mat4.Perspective(1.2f, Width / (float)Height, 0.05f, 512f), CameraMatrices.Projection(cam));
        AssertSame(CameraMatrices.Projection(cam), CameraMatrices.Projection(cam with { Near = 0, Far = 0, OrthoHeight = 0 }));
        CameraMatrices.Fog(cam, false, out float x, out float y, out float z, out float w);
        Assert.Equal((0f, 0f, 0f, 0f), (x, y, z, w));
    }

    [Test]
    public void ClipPlanesAndHeightShapeTheProjection()
    {
        var cam = new Camera(default, 0, 0, 1.2, Width, Height) { Near = 1, Far = 100 };
        AssertSame(Mat4.Perspective(1.2f, Width / (float)Height, 1, 100), CameraMatrices.Projection(cam));
        AssertSame(Mat4.Orthographic(30, Width / (float)Height, 1, 100), CameraMatrices.Projection(cam with { OrthoHeight = 30 }));
    }

    [Test]
    public void BadLengthsAreRefused()
    {
        var cam = new Camera(default, 0, 0, 1.2, Width, Height);
        foreach (double bad in new[] { -1, double.NaN, double.PositiveInfinity })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => _ = cam with { OrthoHeight = bad });
            Assert.Throws<ArgumentOutOfRangeException>(() => _ = cam with { Near = bad });
            Assert.Throws<ArgumentOutOfRangeException>(() => _ = cam with { Far = bad });
            Assert.Throws<ArgumentOutOfRangeException>(() => _ = cam with { FocusDistance = bad });
        }

        Assert.Throws<ArgumentException>(() => CameraMatrices.Projection(cam with { Near = 600 }));
        Assert.Throws<InvalidOperationException>(() => (cam with { Height = 0 }).ScreenRay(0, 0, out _, out _));
    }

    [Test]
    public void TheMiddleOfTheViewLooksForward()
    {
        var down = new Camera(new Double3(4, 50, 6), 0, -Math.PI / 2, 1.2, Width, Height);
        foreach (Camera cam in new[] { down, down with { OrthoHeight = 20 } })
        {
            cam.ScreenRay(Width / 2.0, Height / 2.0, out Double3 origin, out Double3 direction);
            Assert.Equal(cam.Eye, origin);
            Assert.True(Math.Abs(direction.Y + 1) < 1e-12);
            // At yaw 0 the upper edge of a view straight down is towards +Z and the right edge towards -X.
            cam.ScreenRay(Width, 0, out Double3 o, out Double3 d);
            Double3 corner = o + (d * 10);
            Assert.True(corner.X < 4 && corner.Z > 6);
        }
    }

    [Test]
    public void APointOnTheRayOfAPixelIsDrawnAtThatPixel()
    {
        var random = new Random(1234);
        double worst = 0;
        for (int i = 0; i < 4000; i++)
        {
            double scale = (i % 4) switch { 0 => 10, 1 => 1000, 2 => 1e5, _ => 1e7 };
            double pitch = i % 5 == 0 ? -Math.PI / 2 : (random.NextDouble() - 0.5) * Math.PI;
            var cam = new Camera(
                new Double3(Spread(random, scale), Spread(random, 300), Spread(random, scale)),
                Spread(random, Math.PI), pitch, 0.3 + (random.NextDouble() * 1.8), 320 + random.Next(3500), 240 + random.Next(1900))
            {
                OrthoHeight = i % 2 == 0 ? 0 : 1 + (random.NextDouble() * 200),
            };
            double px = random.NextDouble() * cam.Width;
            double py = random.NextDouble() * cam.Height;
            cam.ScreenRay(px, py, out Double3 origin, out Double3 direction);
            Assert.True(Math.Abs(direction.Length - 1) < 1e-12);

            double along = 0.5 + (random.NextDouble() * 300);
            if (!Project(cam, origin + (direction * along), out double x, out double y, out _))
            {
                Assert.Fail("The point is behind the camera.");
            }

            worst = Math.Max(worst, Math.Max(Math.Abs(x - px), Math.Abs(y - py)));
        }

        Assert.True(worst < 0.01, $"off by {worst} pixels");
    }

    [Test]
    public void AParallelViewCullsWhatNoLineOfSightMeets()
    {
        // Straight down from 100 m, 40 x 20 metres of ground in view.
        var cam = new Camera(new Double3(0, 100, 0), 0, -Math.PI / 2, 1.2, 400, 200) { OrthoHeight = 20, Far = 150 };
        Frustum f = Frustum.FromViewProjection(Mat4.Multiply(CameraMatrices.Projection(cam), CameraMatrices.View(cam)));

        // Boxes relative to the eye; X is across the view and Z runs up it.
        Assert.True(f.IntersectsBox(-1, -101, -1, 1, -99, 1));
        Assert.True(f.IntersectsBox(19, -101, -1, 21, -99, 1));
        Assert.False(f.IntersectsBox(21, -101, -1, 23, -99, 1));
        Assert.False(f.IntersectsBox(-23, -101, -1, -21, -99, 1));
        Assert.True(f.IntersectsBox(-1, -101, 9, 1, -99, 11));
        Assert.False(f.IntersectsBox(-1, -101, 11, 1, -99, 13));
        Assert.False(f.IntersectsBox(-1, -101, -13, 1, -99, -11));
        Assert.False(f.IntersectsBox(-1, 1, -1, 1, 3, 1));
        Assert.False(f.IntersectsBox(-1, -200, -1, 1, -160, 1));
    }

    [Test]
    public void FogOfAParallelViewIsMeasuredFromTheFocus()
    {
        var cam = new Camera(default, Math.PI / 2, -Math.PI / 3, 1.2, 100, 100) { OrthoHeight = 10 };
        CameraMatrices.Fog(cam, false, out _, out _, out float z, out float w);
        Assert.Equal((0f, 1f), (z, w));

        CameraMatrices.Fog(cam with { FocusDistance = 50 }, false, out float x, out float y, out z, out w);
        Assert.True(Math.Abs(x - 25) < 1e-4 && Math.Abs(y) < 1e-4);
        Assert.Equal((1f, 1f), (z, w));
    }

    [Test]
    public void FogOfAPerspectiveViewStartsAtTheEyeUnlessAskedForTheFocus()
    {
        var cam = new Camera(default, Math.PI / 2, -Math.PI / 3, 1.2, 100, 100) { FocusDistance = 50 };
        CameraMatrices.Fog(cam, false, out _, out _, out _, out float w);
        Assert.Equal(0f, w);

        CameraMatrices.Fog(cam, true, out float x, out float y, out float z, out w);
        Assert.True(Math.Abs(x - 25) < 1e-4 && Math.Abs(y) < 1e-4);
        Assert.Equal((1f, 1f), (z, w));

        CameraMatrices.Fog(cam with { FocusDistance = 0 }, true, out _, out _, out _, out w);
        Assert.Equal(0f, w);
    }

    private static double Spread(Random random, double half) => ((random.NextDouble() * 2) - 1) * half;

    /// <summary>Where the matrices of the renderer put a world point, in pixels from the upper left corner.</summary>
    private static bool Project(in Camera cam, Double3 point, out double x, out double y, out double depth)
    {
        Mat4 m = CameraMatrices.View(cam);
        Mat4 p = CameraMatrices.Projection(cam);
        Double3 r = point - cam.Eye;
        double vx = (m[0] * r.X) + (m[4] * r.Y) + (m[8] * r.Z);
        double vy = (m[1] * r.X) + (m[5] * r.Y) + (m[9] * r.Z);
        double vz = (m[2] * r.X) + (m[6] * r.Y) + (m[10] * r.Z);
        double cx = (p[0] * vx) + p[12];
        double cy = (p[5] * vy) + p[13];
        double cw = (p[11] * vz) + p[15];
        x = (cx / cw + 1) * cam.Width / 2;
        y = (1 - (cy / cw)) * cam.Height / 2;
        depth = -vz;
        return depth > 0;
    }

    private static void AssertSame(Mat4 expected, Mat4 actual)
    {
        for (int i = 0; i < 16; i++)
        {
            Assert.Equal(BitConverter.SingleToInt32Bits(expected[i]), BitConverter.SingleToInt32Bits(actual[i]), $"element {i}");
        }
    }
}

using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;

namespace RedStrata.Render.GL.Tests;

/// <summary>Pure camera, frustum and section-key math tests (no GL).</summary>
public static class MathTests
{
    private static float[] Transform(in Mat4 m, float x, float y, float z)
    {
        float[] v = { x, y, z, 1f };
        float[] r = new float[4];
        for (int row = 0; row < 4; row++)
        {
            float sum = 0f;
            for (int col = 0; col < 4; col++)
            {
                sum += m[col * 4 + row] * v[col];
            }
            r[row] = sum;
        }
        return r;
    }

    private static Mat4 ViewProjection(float yaw)
    {
        Camera cam = new Camera(new Double3(0, 0, 0), yaw, 0.0, Math.PI / 3.0, 800, 600);
        return Mat4.Multiply(CameraMatrices.Projection(in cam), CameraMatrices.View(in cam));
    }

    [Test]
    public static void PointAheadProjectsToCentre()
    {
        Mat4 vp = ViewProjection(0f);
        float[] c = Transform(in vp, 0f, 0f, 5f);
        Assert.Near(0.0, c[0] / c[3], 1e-4, "NDC x");
        Assert.Near(0.0, c[1] / c[3], 1e-4, "NDC y");
    }

    [Test]
    public static void YawHalfPiLooksAlongPositiveX()
    {
        Mat4 vp = ViewProjection((float)(Math.PI / 2.0));
        float[] c = Transform(in vp, 5f, 0f, 0f);
        Assert.True(c[3] > 0f, "point must be in front of camera");
        Assert.Near(0.0, c[0] / c[3], 1e-4, "NDC x");
        Assert.Near(0.0, c[1] / c[3], 1e-4, "NDC y");
    }

    [Test]
    public static void FrustumAcceptsBoxInFrontRejectsBoxBehind()
    {
        Mat4 vp = ViewProjection(0f);
        Frustum f = Frustum.FromViewProjection(in vp);
        Assert.True(f.IntersectsBox(-1f, -1f, 4f, 1f, 1f, 6f), "box in front");
        Assert.False(f.IntersectsBox(-1f, -1f, -6f, 1f, 1f, -4f), "box behind");
    }

    [Test]
    public static void MatrixAndFrustumKeepEveryElementWhenCopied()
    {
        Mat4 m = default;
        for (int i = 0; i < 16; i++) m[i] = i + 1;
        Mat4 copy = m;
        for (int i = 0; i < 16; i++) Assert.Equal(i + 1f, copy[i], "element " + i);

        Frustum f = default;
        for (int i = 0; i < 6; i++) f[i] = new Vector4(i + 1);
        Frustum planes = f;
        for (int i = 0; i < 6; i++) Assert.Equal(i + 1f, planes[i].W, "plane " + i);
    }

    [Test]
    public static void MatrixAndFrustumRejectIndexOutOfRange()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = default(Mat4)[16]);
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = default(Mat4)[-1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = default(Frustum)[6]);
    }

    // Desktop runtimes copy inline arrays correctly, so only their absence can be checked here.
    [Test]
    public static void RenderAssemblyHasNoInlineArrays()
    {
        foreach (Type type in typeof(Mat4).Assembly.GetTypes())
        {
            Assert.False(type.IsDefined(typeof(InlineArrayAttribute), false) && !type.Name.StartsWith('<'), type.FullName!);
        }
    }

    [Test]
    public static void SectionKeyOriginAndOffset()
    {
        VoxelSectionKey key = new VoxelSectionKey(1, -1, 2);
        Assert.Equal(16.0, key.Origin.X, "origin x");
        Assert.Equal(-16.0, key.Origin.Y, "origin y");
        Assert.Equal(32.0, key.Origin.Z, "origin z");
        key.Offset(new Double3(0.5, 0.0, 0.0), out float x, out float y, out float z);
        Assert.Near(15.5, x, 1e-6, "offset x");
        Assert.Near(-16.0, y, 1e-6, "offset y");
        Assert.Near(32.0, z, 1e-6, "offset z");
    }
}

using System;
using RedStrata.Testing;

namespace RedStrata.Render.GL.Tests;

/// <summary>Tests for cuboid model validation and the CPU mesher (no GL context required).</summary>
public sealed class EntityModelTests
{
    private static readonly CuboidFaceLayers Layers = new(1, 2, 3, 4, 5, 6);

    private static CuboidPart Part(float size, float ox, float oy, float oz, int parent = -1,
        float px = 0f, float py = 0f, float pz = 0f)
        => new(size, size, size, px, py, pz, ox, oy, oz, Layers, parent);

    private static (float X, float Y, float Z) Mean(ReadOnlySpan<float> v, int firstVertex, int vertexCount)
    {
        float x = 0f;
        float y = 0f;
        float z = 0f;
        for (int i = firstVertex; i < firstVertex + vertexCount; i++)
        {
            x += v[i * EntityRenderer.FloatsPerVertex];
            y += v[i * EntityRenderer.FloatsPerVertex + 1];
            z += v[i * EntityRenderer.FloatsPerVertex + 2];
        }

        return (x / vertexCount, y / vertexCount, z / vertexCount);
    }

    [Test]
    public void QuadCountIsSixPerPart()
    {
        CuboidModel model = new(new[] { Part(16f, 0, 0, 0), Part(4f, 20, 0, 0), Part(4f, 30, 0, 0) });
        float[] output = new float[3 * 36 * EntityRenderer.FloatsPerVertex];
        int vertices = EntityRenderer.BuildQuads(model, new CuboidPose(0, 0, 0, 0, 1f, 1f, 0f), default, output);
        Assert.Equal(3 * 6 * 6, vertices);
    }

    [Test]
    public void UnitCubeAtOriginSpansZeroToOne()
    {
        CuboidModel model = new(new[] { Part(16f, 0, 0, 0) });
        float[] output = new float[36 * EntityRenderer.FloatsPerVertex];
        EntityRenderer.BuildQuads(model, new CuboidPose(0, 0, 0, 0, 1f, 1f, 0f), default, output);
        float minX = 9f, minY = 9f, minZ = 9f, maxX = -9f, maxY = -9f, maxZ = -9f;
        for (int i = 0; i < 36; i++)
        {
            float x = output[i * EntityRenderer.FloatsPerVertex];
            float y = output[i * EntityRenderer.FloatsPerVertex + 1];
            float z = output[i * EntityRenderer.FloatsPerVertex + 2];
            minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
            minZ = Math.Min(minZ, z); maxZ = Math.Max(maxZ, z);
        }

        Assert.Near(0.0, minX, 1e-5);
        Assert.Near(1.0, maxX, 1e-5);
        Assert.Near(0.0, minY, 1e-5);
        Assert.Near(1.0, maxY, 1e-5);
        Assert.Near(0.0, minZ, 1e-5);
        Assert.Near(1.0, maxZ, 1e-5);
        // First face is +X: its layer and shade are written per vertex.
        Assert.Equal(1f, output[5]);
        Assert.Equal(0.6f, output[6]);
    }

    [Test]
    public void YawHalfPiRotatesPlusZToPlusX()
    {
        // A small cube one block ahead along +Z.
        CuboidModel model = new(new[] { Part(1f, -0.5f, 0, 16f) });
        float[] output = new float[36 * EntityRenderer.FloatsPerVertex];
        EntityRenderer.BuildQuads(model, new CuboidPose(0, 0, 0, Math.PI / 2, 1f, 1f, 0f), default, output);
        (float x, float y, float z) = Mean(output, 0, 36);
        Assert.Near(16.5 / 16.0, x, 0.001);
        Assert.Near(0.0, z, 0.01);
    }

    [Test]
    public void PoseTranslatesRelativeToEye()
    {
        CuboidModel model = new(new[] { Part(16f, 0, 0, 0) });
        float[] output = new float[36 * EntityRenderer.FloatsPerVertex];
        EntityRenderer.BuildQuads(model, new CuboidPose(100, 64, -50, 0, 1f, 1f, 0f), default, output, 98, 60, -50);
        (float x, float y, float z) = Mean(output, 0, 36);
        Assert.Near(2.5, x, 1e-4);
        Assert.Near(4.5, y, 1e-4);
        Assert.Near(0.5, z, 1e-4);
    }

    [Test]
    public void ChildInheritsParentPitch()
    {
        CuboidModel model = new(new[]
        {
            Part(1f, 0, 0, 0, -1, 0, 0, 0),
            Part(1f, 0, 0, 16f, 0, 0, 0, 0),
        });
        float[] output = new float[2 * 36 * EntityRenderer.FloatsPerVertex];
        float[] pitch = { (float)(Math.PI / 2), 0f };
        EntityRenderer.BuildQuads(model, new CuboidPose(0, 0, 0, 0, 1f, 1f, 0f), pitch, output);
        // Parent pitch of 90 degrees swings the child from z=+1 down to y=-1.
        (float x, float y, float z) = Mean(output, 36, 36);
        Assert.Near(-1.0, y, 0.05);
        Assert.Near(0.0, z, 0.05);
        // With no pitch the child stays ahead.
        EntityRenderer.BuildQuads(model, new CuboidPose(0, 0, 0, 0, 1f, 1f, 0f), default, output);
        (_, float y0, float z0) = Mean(output, 36, 36);
        Assert.Near(0.0, y0, 0.05);
        Assert.Near(1.0, z0, 0.05);
    }

    [Test]
    public void InvalidPartsThrow()
    {
        Assert.Throws<ArgumentException>(() => new CuboidModel(new[] { Part(1f, 0, 0, 0, 0) }));
        Assert.Throws<ArgumentException>(() => new CuboidModel(new[] { Part(1f, 0, 0, 0), Part(1f, 0, 0, 0, 2) }));
        Assert.Throws<ArgumentException>(() => new CuboidModel(new[] { Part(1f, 0, 0, 0), Part(1f, 0, 0, 0, -2) }));
        Assert.Throws<ArgumentException>(() => new CuboidModel(new[] { Part(0f, 0, 0, 0) }));
        Assert.Throws<ArgumentException>(() => new CuboidModel(Array.Empty<CuboidPart>()));
    }

    [Test]
    public void SmallOutputThrows()
    {
        CuboidModel model = new(new[] { Part(1f, 0, 0, 0) });
        Assert.Throws<ArgumentException>(() =>
            EntityRenderer.BuildQuads(model, new CuboidPose(0, 0, 0, 0, 1f, 1f, 0f), default, new float[10]));
    }
}

using System;
using RedStrata.Testing;

namespace RedStrata.Render.GL.Tests;

/// <summary>Quad index pattern tests (no GL).</summary>
public static class IndexTests
{
    [Test]
    public static void FillPatternTwoQuads()
    {
        uint[] buf = new uint[12];
        QuadIndexBuffer.FillPattern(buf, 2);
        uint[] expected = { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 };
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], buf[i], "index " + i);
        }
    }
}

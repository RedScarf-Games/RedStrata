using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using Sandbox.Game;

namespace Sandbox.Tests;

/// <summary>Determinism: the same seed and the same players lead to the same state.</summary>
public static class SandboxDeterminismTests
{
    private static ulong RunScript()
    {
        using var h = new SandboxHarness();
        var a = h.AddClient("alpha", 4021);
        var b = h.AddClient("bravo", 4022);
        h.Join(a);
        h.Join(b);
        h.Run(500);
        a.Input = new WalkInput(1, 0);
        b.Place(new Int3(12, 10, 8));
        h.Run(1000);
        a.Input = new WalkInput(0, 1, Jump: true);
        h.Run(1000);
        return a.World.Entities.ComputeStateHash(0) ^ (b.World.Entities.ComputeStateHash(0) * 31UL);
    }

    /// <summary>Two servers run the same script and end with equal states.</summary>
    [Test]
    public static void SameScriptSameState() => Assert.Equal(RunScript(), RunScript(), "state hashes match");
}

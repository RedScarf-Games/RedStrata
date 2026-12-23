using RedStrata.Entities;
using RedStrata.Testing;

namespace RedStrata.Entities.Tests;

/// <summary>State hash of entity worlds: determinism, sensitivity to data and handles.</summary>
public static class StateHashTests
{
    private static void Populate(EntityWorld w)
    {
        Entity a = w.Create();
        w.Add(a, new Pos(1, 2));
        w.Add(a, new Mark { Value = 7 });
        Entity b = w.Create();
        w.Add(b, new Pos(3, 4));
        Entity c = w.Create();
        w.Add(c, new Vel(5, 6));
    }

    [Test]
    public static void SameOperationsGiveEqualHash()
    {
        var w1 = new EntityWorld();
        var w2 = new EntityWorld();
        Populate(w1);
        Populate(w2);
        Assert.Equal(w1.ComputeStateHash(), w2.ComputeStateHash());
        Assert.Equal(w1.ComputeStateHash(42), w2.ComputeStateHash(42));
        Assert.NotEqual(w1.ComputeStateHash(1), w1.ComputeStateHash(2));
    }

    [Test]
    public static void TypeFirstTouchOrderDoesNotChangeHash()
    {
        var w1 = new EntityWorld();
        w1.Query().With<Pos>().Build();
        w1.Query().With<Mark>().Build();
        var w2 = new EntityWorld();
        w2.Query().With<Mark>().Build();
        w2.Query().With<Pos>().Build();

        foreach (EntityWorld w in new[] { w1, w2 })
        {
            Entity e = w.Create();
            w.Add(e, new Pos(1, 2));
            w.Add(e, new Mark { Value = 9 });
        }
        Assert.Equal(w1.ComputeStateHash(), w2.ComputeStateHash());
    }

    [Test]
    public static void SingleByteChangeChangesHash()
    {
        var w = new EntityWorld();
        Populate(w);
        ulong before = w.ComputeStateHash();
        Assert.Equal(before, w.ComputeStateHash());

        // Changing one byte of Mark.Value (7 -> 8) must change the hash.
        Entity marked = FindWithMark(w);
        w.Set(marked, new Mark { Value = 8 });
        Assert.NotEqual(before, w.ComputeStateHash());
    }

    [Test]
    public static void DestroyAndRecreateChangesHash()
    {
        var w = new EntityWorld();
        Entity e = w.Create();
        w.Add(e, new Pos(1, 2));
        ulong before = w.ComputeStateHash();

        Assert.True(w.Destroy(e));
        Entity f = w.Create();
        w.Add(f, new Pos(1, 2));
        Assert.Equal(e.Index, f.Index);
        Assert.NotEqual(e.Generation, f.Generation);
        Assert.NotEqual(before, w.ComputeStateHash());
    }

    private static Entity FindWithMark(EntityWorld w)
    {
        Entity found = default;
        foreach (Archetype arch in w.Archetypes)
        {
            if (!arch.Has(TypeIndex<Mark>.Value))
            {
                continue;
            }
            foreach (Chunk c in arch.Chunks)
            {
                if (c.Count > 0)
                {
                    found = c.Entities[0];
                    return found;
                }
            }
        }
        return found;
    }
}

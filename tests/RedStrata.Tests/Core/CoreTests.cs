using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using RedStrata.Core.Collections;
using RedStrata.Core.Determinism;
using RedStrata.Core.Jobs;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Testing;

namespace RedStrata.Tests.Core;

public sealed class MathTests
{
    [Test]
    public void FloorDivAndModHandleNegatives()
    {
        Assert.Equal(-1, MathX.FloorDiv(-1, 16));
        Assert.Equal(-1, MathX.FloorDiv(-16, 16));
        Assert.Equal(-2, MathX.FloorDiv(-17, 16));
        Assert.Equal(0, MathX.FloorDiv(15, 16));
        Assert.Equal(15, MathX.FloorMod(-1, 16));
        Assert.Equal(0, MathX.FloorMod(-16, 16));
    }

    [Test]
    public void FixedFloorAndCeilCells()
    {
        Assert.Equal(-1, new Fixed(-1).FloorCell);
        Assert.Equal(0, new Fixed(0).FloorCell);
        Assert.Equal(1, new Fixed(257).FloorCell);
        Assert.Equal(1, new Fixed(1).CeilCell);
        Assert.Equal(0, new Fixed(-255).CeilCell);
        Assert.Equal(128, Fixed.FromMetres(0.5).Raw);
    }

    [Test]
    public void PackRoundTrips()
    {
        long k = MathX.Pack(-524288, 524287);
        Assert.Equal(-524288, MathX.UnpackX(k));
        Assert.Equal(524287, MathX.UnpackZ(k));
    }

    [Test]
    public void AabbCellRangeExcludesTouchingFaces()
    {
        var box = new Aabb(new Double3(0, 0, 0), new Double3(1, 2, 1));
        box.CellRange(out Int3 first, out Int3 last);
        Assert.Equal(new Int3(0, 0, 0), first);
        Assert.Equal(new Int3(0, 1, 0), last);
    }
}

public sealed class DeterminismTests
{
    [Test]
    public void DetMathMatchesPlatformMathClosely()
    {
        var rng = new DetRandom(42);
        for (int i = 0; i < 20000; i++)
        {
            double x = (rng.NextDouble() * 2 - 1) * 1000;
            Assert.Near(Math.Sin(x), DetMath.Sin(x), 1e-13, $"sin({x})");
            Assert.Near(Math.Cos(x), DetMath.Cos(x), 1e-13, $"cos({x})");
            double y = rng.NextDouble() * 40 - 20;
            Assert.Near(Math.Exp(y), DetMath.Exp(y), Math.Exp(y) * 1e-14, $"exp({y})");
            double p = rng.NextDouble() * 1e6 + 1e-9;
            Assert.Near(Math.Log(p), DetMath.Log(p), 1e-13, $"log({p})");
            double a = (rng.NextDouble() * 2 - 1) * 50;
            Assert.Near(Math.Atan(a), DetMath.Atan(a), 1e-15, $"atan({a})");
            double b = rng.NextDouble() * 2 - 1;
            Assert.Near(Math.Atan2(a, b), DetMath.Atan2(a, b), 1e-14, $"atan2({a},{b})");
        }
        Assert.Near(Math.Pow(2.5, 3.7), DetMath.Pow(2.5, 3.7), 1e-12);
        Assert.Equal(-8.0, Math.Round(DetMath.Pow(-2, 3), 12));
    }

    [Test]
    public void HashIsStableAcrossRuns()
    {
        // Golden values: these must never change, worlds depend on them.
        Assert.Equal(0xE220A8397B1DCDAFUL, Hash64.Finalize(Hash64.Golden)); // SplitMix64 reference: first output for seed 0
        Assert.Equal(Hash64.Mix3(7, 1, 2, 3), Hash64.Mix3(7, 1, 2, 3));
        Assert.NotEqual(Hash64.Mix3(7, 1, 2, 3), Hash64.Mix3(7, 3, 2, 1));
    }

    [Test]
    public void NoiseIsBoundedAndContinuous()
    {
        double prev = Noise.Gradient2(1, 0, 0);
        for (int i = 1; i < 5000; i++)
        {
            double x = i * 0.01;
            double n = Noise.Gradient2(1, x, x * 0.37);
            Assert.InRange(n, -1.5, 1.5);
            Assert.True(Math.Abs(n - prev) < 0.1, "noise should be continuous");
            prev = n;
            Assert.InRange(Noise.Gradient3(9, x, -x, x * 2), -1.5, 1.5);
        }
        Assert.Equal(Noise.Fbm2(5, 123.25, -77.5, 5), Noise.Fbm2(5, 123.25, -77.5, 5));
        // Far from the origin (400 km) still works.
        Assert.InRange(Noise.Fbm2(5, 400_000.3, -400_000.7, 4), -1.5, 1.5);
    }
}

public sealed class CollectionTests
{
    [Test]
    public void LongMapBehavesLikeDictionary()
    {
        var map = new LongMap<int>();
        var reference = new Dictionary<long, int>();
        var rng = new DetRandom(3);
        for (int i = 0; i < 100_000; i++)
        {
            long key = rng.Next(-500, 500) * 1_000_003L;
            int op = rng.Next(3);
            if (op == 0)
            {
                map[key] = i;
                reference[key] = i;
            }
            else if (op == 1)
            {
                Assert.Equal(reference.Remove(key), map.Remove(key));
            }
            else
            {
                Assert.Equal(reference.TryGetValue(key, out int rv), map.TryGetValue(key, out int mv));
                Assert.Equal(rv, mv);
            }
        }
        Assert.Equal(reference.Count, map.Count);
        int seen = 0;
        foreach (var kv in map)
        {
            Assert.Equal(reference[kv.Key], kv.Value);
            seen++;
        }
        Assert.Equal(reference.Count, seen);
    }

    [Test]
    public void PackedArrayStoresValues()
    {
        foreach (int bits in new[] { 1, 2, 4, 5, 8, 13, 16, 32 })
        {
            var a = new PackedArray(4096, bits);
            var rng = new DetRandom((ulong)bits);
            var values = new int[4096];
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = bits == 32 ? (int)rng.NextU64() : rng.Next(1 << bits);
                a[i] = values[i];
            }
            for (int i = 0; i < values.Length; i++) Assert.Equal(values[i], a[i]);
        }
    }

    [Test]
    public void RingBufferWrapsAndGrows()
    {
        var r = new RingBuffer<int>(2);
        for (int i = 0; i < 10; i++) r.PushBack(i);
        r.PushFront(-1);
        Assert.Equal(-1, r.PopFront());
        Assert.Equal(9, r.PopBack());
        Assert.Equal(0, r[0]);
        Assert.Equal(9, r.Count);
    }
}

public sealed class SerializationTests
{
    [Test]
    public void RoundTripsPrimitivesAndVarints()
    {
        using var w = new ByteWriter(4);
        w.WriteU8(7);
        w.WriteVarU64(ulong.MaxValue);
        w.WriteVarI32(-123456);
        w.WriteVarI64(long.MinValue);
        w.WriteF64(Math.PI);
        w.WriteString("Привет, world");
        w.WriteBool(true);
        var r = new ByteReader(w.WrittenSpan);
        Assert.Equal((byte)7, r.ReadU8());
        Assert.Equal(ulong.MaxValue, r.ReadVarU64());
        Assert.Equal(-123456, r.ReadVarI32());
        Assert.Equal(long.MinValue, r.ReadVarI64());
        Assert.Equal(Math.PI, r.ReadF64());
        Assert.Equal("Привет, world", r.ReadString(64));
        Assert.True(r.ReadBool());
        r.ExpectEnd();
    }

    [Test]
    public void RejectsTruncatedAndOversizedData()
    {
        Assert.Throws<WireFormatException>(() => new ByteReader(new byte[] { 0x80 }).ReadVarU64());
        Assert.Throws<WireFormatException>(() => new ByteReader(new byte[] { 1, 2 }).ReadU32());
        Assert.Throws<WireFormatException>(() => new ByteReader(new byte[] { 200, 1 }).ReadCount(100));
        Assert.Throws<WireFormatException>(() => new ByteReader(new byte[] { 2, 0xC3, 0x28 }).ReadString(10));
    }

    [Test]
    public void ChecksumsMatchReferenceVectors()
    {
        Assert.Equal(0xE3069283u, Crc32C.Compute(Encoding.ASCII.GetBytes("123456789")));
        Assert.Equal(0xEF46DB3751D8E999UL, XxHash64.Compute([]));
        byte[] big = new byte[1000];
        for (int i = 0; i < big.Length; i++) big[i] = (byte)i;
        Assert.Equal(XxHash64.Compute(big), XxHash64.Compute(big));
        Assert.NotEqual(XxHash64.Compute(big), XxHash64.Compute(big.AsSpan(1)));
    }
}

public sealed class JobTests
{
    [Test]
    public void ParallelForVisitsEveryIndexOnce()
    {
        using var jobs = new JobScheduler(4);
        int[] hits = new int[10_000];
        jobs.ParallelFor(hits.Length, i => Interlocked.Increment(ref hits[i]));
        foreach (int h in hits) Assert.Equal(1, h);
    }

    [Test]
    public void ScheduledJobsCompleteAndReportErrors()
    {
        using var jobs = new JobScheduler(2);
        int value = 0;
        jobs.Schedule(() => Interlocked.Exchange(ref value, 5)).Wait();
        Assert.Equal(5, value);
        var failing = jobs.Schedule(() => throw new InvalidOperationException("boom"));
        Assert.Throws<AggregateException>(failing.Wait);
    }
}

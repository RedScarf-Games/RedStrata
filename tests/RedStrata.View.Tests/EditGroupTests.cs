using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.View.Tests;

/// <summary>What an edit changes in several sections appears in one frame.</summary>
public sealed class EditGroupTests
{
    [Test]
    public void LandIsClosedInEveryFrameOfRandomEdits()
    {
        for (int seed = 0; seed < 6; seed++)
        {
            bool stepped = (seed & 1) != 0;
            using var s = new ViewStage(stepped: stepped, steppedRock: stepped);
            s.Options = s.Options with { UploadMs = seed < 2 ? 3 : 0, GatherMs = seed < 4 ? 10 : 0 };
            s.Open(s.Dark);
            s.Complete();
            Assert.Equal(0, Openings.Count(s.Sink));
            var random = new Random(seed);

            // The meshes of one edit are ready at different times.
            s.Builder.Building = at => Thread.SpinWait(((at.Cx * 7) + (at.Sy * 3) + (at.Cz * 5) & 7) * 4000);
            int shown = s.Sink.SetCount, frames = 0;
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; frames < 30; i++)
            {
                Assert.True(Stopwatch.GetElapsedTime(start).TotalSeconds < 60, $"only {frames} frames with something new");
                for (int n = random.Next(3); n > 0; n--)
                {
                    Edit(s, random, stepped, i % 60 == 0 ? 40 : 1 + random.Next(8));
                }

                s.Step(s.Eye);
                if (s.Sink.SetCount != shown)
                {
                    shown = s.Sink.SetCount;
                    frames++;
                    Assert.Equal(0, Openings.Count(s.Sink), $"openings in frame {i} of {seed}");
                }

                Thread.SpinWait(20_000);
            }

            s.Complete();
            Assert.Equal(0, Openings.Count(s.Sink));
            s.CheckMeshes(s.Dark);
        }
    }

    [Test]
    public void SlopesOnBothSidesOfABorderChangeInOneFrame()
    {
        using var s = new ViewStage(smooth: true);
        s.Options = s.Options with { UploadMs = 0 };
        s.Open(s.Dark);
        s.Complete();
        s.CheckMeshes(s.Dark);
        s.Builder.Building = at => Thread.SpinWait(((at.Cx * 7) + (at.Sy * 3) + (at.Cz * 5) & 7) * 4000);
        var random = new Random(4);
        int several = 0;
        for (int i = 0; i < 60; i++)
        {
            // Columns at the corner of a section, where an edit reaches the slopes of up to eight sections.
            int x = (random.Next(-1, 3) * 16) - random.Next(2), z = (random.Next(-1, 3) * 16) - random.Next(2);
            Assert.True(s.Voxels.TryGetSurface(x, z, out Fixed top, out _));
            switch (i % 4)
            {
                case 0:
                    s.Voxels.Fill(new Int3(x, top.CeilCell, z), s.Rock);
                    break;
                case 1:
                    s.Voxels.Fill(new Int3(x, top.CeilCell - 1, z), default);
                    break;
                default:
                    s.Voxels.SetSurface(x, z, new Fixed(i % 8 < 4 ? (8 * 256) + random.Next(-150, 150) : top.Raw + random.Next(1, 200)), s.Soil);
                    break;
            }

            s.Sink.Sets.Clear();
            s.Until(() => s.Sink.Sets.Count > 0 || s.View.IsComplete, "something new");
            several += s.Sink.Sets.Count > 1 ? 1 : 0;
            s.CheckMeshes(s.Dark); // the first frame with something new has all of it
        }

        Assert.True(several > 40, $"{several} edits in several sections");
    }

    [Test]
    public void AnEditTwoCellsAboveABorderChangesTheSlopeBelowIt()
    {
        using var s = new ViewStage(smooth: true);
        s.Open(s.Dark);
        s.Complete();
        const int border = 16 * 256;
        s.Voxels.SetSurface(8, 8, new Fixed(border - 20), s.Soil); // its top is in the lower section
        s.Voxels.SetSurface(9, 8, new Fixed(border + 180), s.Soil);
        s.Voxels.SetSurface(8, 9, new Fixed(border + 170), s.Soil);
        s.Voxels.SetSurface(9, 9, new Fixed(border + 256 + 100), s.Soil);
        s.Complete();
        s.CheckMeshes(s.Dark);
        s.Sink.Sets.Clear();
        s.Voxels.SetSurface(9, 9, new Fixed(border + 256 + 30), s.Soil); // only the cell at 17
        s.Complete();
        Assert.True(s.Sink.Sets.ContainsKey(new SectionPos(0, 0, 0)) && s.Sink.Sets.ContainsKey(new SectionPos(0, 1, 0)));
        s.CheckMeshes(s.Dark);
    }

    [Test]
    public void EditsThatShareNoBorderDoNotWaitForEachOther()
    {
        using var s = new ViewStage();
        s.Open(s.Dark);
        s.Complete();
        using var gate = new ManualResetEventSlim();
        var slow = new SectionPos(0, 1, 0);
        s.Builder.Building = at =>
        {
            if (at == slow)
            {
                gate.Wait();
            }
        };
        s.Sink.Sets.Clear();
        s.Voxels.Fill(new Int3(8, 24, 8), s.Rock);
        s.Voxels.Fill(new Int3(24, 24, 8), s.Rock); // next to it, but inside its section
        s.Until(() => s.Sink.Sets.ContainsKey(new SectionPos(1, 1, 0)), "the free one");
        Assert.False(s.Sink.Sets.ContainsKey(slow));

        // This one is in both sections, and the first of them is still with a worker.
        s.Voxels.Fill(new Int3(15, 24, 8), s.Rock);
        s.Sink.Sets.Clear();
        s.Idle();
        Assert.Equal(0, s.Sink.Sets.Count);
        gate.Set();
        s.Complete();
        Assert.Equal((2, 1), (s.Sink.Sets[slow], s.Sink.Sets[new SectionPos(1, 1, 0)]));
        s.CheckMeshes(s.Dark);
    }

    [Test]
    public void NeighbourThatIsNotReadyHoldsUpAnEditForASecond()
    {
        using var s = new ViewStage();
        s.Open(s.Dark);
        s.Complete();
        s.Ready = (x, z) => x < 2;
        s.Voxels.Fill(new Int3(15, 24, 8), s.Rock); // the section behind the border reads the column that is gone
        s.Sink.Sets.Clear();
        s.Idle();
        Assert.Equal(0, s.Sink.Sets.Count);
        s.Time.Seconds += 2;
        s.Until(() => s.Sink.Sets.ContainsKey(new SectionPos(0, 1, 0)), "the section that can be read");
        Assert.False(s.Sink.Sets.ContainsKey(new SectionPos(1, 1, 0)));
        s.Ready = (_, _) => true;
        s.Complete();
        s.CheckMeshes(s.Dark);
    }

    [Test]
    public void GroupsHaveALimit()
    {
        using var s = new ViewStage();
        s.Radius = 6;
        s.Open(s.Dark);
        s.Complete();
        s.Sink.Sets.Clear();
        for (int i = 0; i < 208 * 208; i++)
        {
            s.Voxels.SetColumn((i % 208) - 96, (i / 208) - 96, [TerrainSpan.Make(-32, 3, s.Rock, default)]);
        }

        // 13 x 13 x 4 sections.
        int most = 0;
        s.Until(() =>
        {
            most = Math.Max(most, s.Sink.Sets.Values.Sum());
            s.Sink.Sets.Clear();
            return s.View.IsComplete;
        });
        Assert.InRange(most, 200, 2 * WorldView.MaxGroup);
        Assert.Equal(0, Openings.Count(s.Sink));
        s.CheckMeshes(s.Dark);
    }

    private static void Edit(ViewStage s, Random random, bool stepped, int size)
    {
        // Mostly across borders.
        int x = (random.Next(-1, 3) * 16) - random.Next(size + 1), z = (random.Next(-1, 3) * 16) - random.Next(size + 1);
        int y = random.Next(5) == 0 ? -random.Next(Math.Min(size, 6) + 1) : random.Next(-20, 20), high = Math.Min(size, 6);
        int part = random.Next(256), kind = random.Next(3);
        for (int i = 0; i < size * size; i++)
        {
            int cx = x + (i % size), cz = z + (i / size);
            if (kind == 0 && stepped)
            {
                s.Voxels.SetSurface(cx, cz, new Fixed((y * 256) + part), s.Loam);
                continue;
            }

            for (int cy = y; cy < y + high; cy++)
            {
                s.Voxels.Fill(new Int3(cx, cy, cz), kind == 1 ? s.Rock : default);
            }
        }
    }
}

/// <summary>
/// Finds missing faces in what a sink shows. Along any line through opaque land that hides all its inner faces, one enters and leaves in turn.
/// </summary>
internal static class Openings
{
    private const int Height = (2 * 101) + 1; // in a cell, in 1/512 m; no face ends there

    public static int Count(FakeSink sink)
    {
        var faces = new List<long>();
        foreach ((SectionPos at, (byte[] opaque, _, byte[] surface)) in sink.Shown)
        {
            for (int i = 0; i < opaque.Length; i += 32)
            {
                int normal = opaque[i + 3] & 7;
                Assert.True(normal < 6);
                Add(at, opaque.AsSpan(i, 32), 8, normal >> 1, (normal & 1) == 0);
            }

            for (int i = 0; i < surface.Length; i += 64)
            {
                int axis = surface[i + 8] != 0 ? 0 : surface[i + 9] != 0 ? 1 : 2;
                Add(at, surface.AsSpan(i, 64), 16, axis, (sbyte)surface[i + 8 + axis] > 0);
            }
        }

        faces.Sort();
        int openings = 0;
        for (int i = 1; i < faces.Count; i++)
        {
            openings += faces[i] >> 24 == faces[i - 1] >> 24 && ((faces[i] ^ faces[i - 1]) & 1) == 0 ? 1 : 0;
        }

        return openings;

        void Add(SectionPos at, ReadOnlySpan<byte> quad, int stride, int axis, bool leaves)
        {
            Span<int> low = stackalloc int[3], high = stackalloc int[3];
            for (int k = 0; k < 3; k++)
            {
                (low[k], high[k]) = (int.MaxValue, int.MinValue);
                int corner = ((k == 0 ? at.Cx : k == 1 ? at.Sy : at.Cz) + 8) * 16 * 512; // positive
                for (int i = 0; i < 4; i++)
                {
                    int v = corner + (stride == 8 ? quad[(i * 8) + k] * 512 : BinaryPrimitives.ReadInt16LittleEndian(quad[((i * 16) + (k * 2))..]) * 2);
                    (low[k], high[k]) = (Math.Min(low[k], v), Math.Max(high[k], v));
                }

                if (stride == 16 && k != axis)
                {
                    (low[k], high[k]) = (low[k] + 2, high[k] - 2); // the overlap of the stepped mesher
                }
            }

            int u = axis == 0 ? 1 : 0, w = axis == 2 ? 1 : 2;
            for (int a = low[u] >> 9; a <= high[u] >> 9; a++)
            {
                for (int b = low[w] >> 9; b <= high[w] >> 9; b++)
                {
                    if (IsIn(a, u, low, high) && IsIn(b, w, low, high))
                    {
                        faces.Add(((long)axis << 56) | ((long)a << 40) | ((long)b << 24) | ((long)low[axis] << 1) | (leaves ? 1L : 0));
                    }
                }
            }

            static bool IsIn(int cell, int k, ReadOnlySpan<int> low, ReadOnlySpan<int> high)
            {
                int sample = (cell * 512) + (k == 1 ? Height : 256);
                return sample > low[k] && sample < high[k];
            }
        }
    }
}

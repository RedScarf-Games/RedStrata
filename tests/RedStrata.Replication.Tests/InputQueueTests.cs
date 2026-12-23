using System;
using System.Collections.Generic;
using RedStrata.Replication.Session;
using RedStrata.Testing;

namespace RedStrata.Replication.Tests;

/// <summary>Player inputs over an unreliable link: both sides stay in step, and nothing a client sends gains it anything.</summary>
public sealed class InputQueueTests
{
    private const int Rate = 60;

    private static byte[] Packet(ulong newest, params byte[][] inputs)
    {
        var bytes = new List<byte> { SessionMessages.TypeInput };
        bytes.AddRange(BitConverter.GetBytes(newest));
        bytes.Add((byte)inputs.Length);
        foreach (byte[] input in inputs)
        {
            bytes.Add((byte)input.Length);
            bytes.AddRange(input);
        }

        return bytes.ToArray();
    }

    private static byte[] Take(InputQueue queue) => queue.TryTake(out ReadOnlySpan<byte> input) ? input.ToArray() : [];

    /// <summary>
    /// The server position after input n must be the client position after input n. That holds exactly for an input that stays the
    /// same, whatever is lost, because each repeat uses up the number that it stands for.
    /// </summary>
    [Test]
    public void AConstantInputHasNoErrorUnderLoss()
    {
        foreach (double loss in new[] { 0, 0.05, 0.3, 0.6 })
        {
            var queue = new InputQueue(Rate);
            var writer = new InputWriter();
            ulong rng = 11;
            long server = 0;
            int late = 0;
            for (int tick = 0; tick < 20_000; tick++)
            {
                byte[] packet = writer.Next([5]).ToArray();
                if (ReplRng.Next(ref rng) % 1000 >= loss * 1000) Assert.True(queue.Receive(packet));
                if (Take(queue) is [5]) server++;
                if (server != (long)queue.LastUsed) late++;
            }

            // Only the start may skip numbers: the queue starts with the newest inputs.
            Assert.True(loss > 0.5 || late == 0, late + " ticks out of step at loss " + loss);
            Assert.True(loss == 0 || queue.Repeated > 0);
            Assert.True(queue.LastUsed + 3 > writer.Last, "behind: " + queue.LastUsed + " of " + writer.Last);
        }
    }

    /// <summary>A repeated input is not used again when it comes late, and the next ones keep their ticks.</summary>
    [Test]
    public void ALateInputIsDroppedAndItsNumberStaysUsed()
    {
        var queue = new InputQueue(Rate);
        Assert.Equal(0, Take(queue).Length);
        queue.Receive(Packet(2, [1], [2]));
        Assert.SequenceEqual(new byte[] { 1 }, Take(queue));
        Assert.Equal((int?)1, queue.Waiting);
        Assert.SequenceEqual(new byte[] { 2 }, Take(queue));
        Assert.SequenceEqual(new byte[] { 2 }, Take(queue), "3 is missing");
        Assert.Equal((3UL, (int?)-1), (queue.LastUsed, queue.Waiting));
        queue.Receive(Packet(3, [3]));
        queue.Receive(Packet(5, [4], [5]));
        queue.Receive(Packet(5, [99], [99])); // what was sent once does not change
        Assert.SequenceEqual(new byte[] { 4 }, Take(queue));
        Assert.SequenceEqual(new byte[] { 5 }, Take(queue));
        Assert.Equal((5UL, 1L, 0L), (queue.LastUsed, queue.Repeated, queue.Refused));
    }

    /// <summary>When nothing comes, the last input is repeated for a short time, then the player stands and no number is used up.</summary>
    [Test]
    public void AfterAPauseThePlayerStandsAndGoesOn()
    {
        foreach (int rate in new[] { 1, 20, 60, 240 })
        {
            var queue = new InputQueue(rate);
            var writer = new InputWriter();
            for (int i = 0; i < 50; i++)
            {
                queue.Receive(writer.Next([(byte)i]));
                queue.TryTake(out _);
            }

            int moves = 0;
            for (int i = 0; i < 1000; i++) moves += Take(queue).Length;
            Assert.True(moves >= queue.RepeatLimit && moves <= queue.RepeatLimit + InputQueue.StartWaiting, moves + " moves in the pause");
            Assert.True(queue.IsStanding && queue.Waiting is null);
            Assert.True(queue.LastUsed > writer.Last, "repeats use numbers that the client did not send");

            // The client leaves out what the server can have used at most. Then every input counts again, each once.
            writer.Skip(queue.RepeatLimit + 1);
            ulong from = writer.Last;
            var used = new List<byte>();
            for (int i = 0; i < 30; i++)
            {
                queue.Receive(writer.Next([(byte)(100 + i)]));
                used.AddRange(Take(queue));
            }

            for (int i = 0; i < used.Count; i++) Assert.Equal((byte)(100 + i), used[i]);
            Assert.True(used.Count >= 29, used.Count + " of 30 used");
            Assert.Equal(from + (ulong)used.Count, queue.LastUsed);
        }
    }

    /// <summary>An input that comes alone is used too, without waiting for a second one for ever.</summary>
    [Test]
    public void ASingleInputIsUsed()
    {
        var queue = new InputQueue(Rate);
        queue.Receive(Packet(1, [7]));
        int moves = 0;
        for (int i = 0; i < InputQueue.StartWaiting; i++) moves += Take(queue).Length;
        Assert.Equal(1, moves);
    }

    /// <summary>One input per tick, however many come and whatever their numbers are.</summary>
    [Test]
    public void SendingMoreGainsNothing()
    {
        foreach (int skip in new[] { 0, 1, 7, 100, InputQueue.MaxAhead - 1 })
        {
            var queue = new InputQueue(Rate);
            var writer = new InputWriter();
            const int Ticks = 2000;
            int moves = 0;
            for (int tick = 0; tick < Ticks; tick++)
            {
                for (int i = 0; i < 5; i++)
                {
                    queue.Receive(writer.Next([1]));
                    writer.Skip(skip);
                }

                moves += Take(queue).Length;
                Assert.True(queue.Waiting is null or <= 64);
            }

            Assert.True(moves <= Ticks, moves + " moves in " + Ticks + " ticks");
        }

        // A fast client is cut back rather than served late: this is the last limit, the pace of an honest client avoids it.
        var fast = new InputQueue(Rate);
        var w = new InputWriter();
        for (int tick = 0; tick < 1000; tick++)
        {
            fast.Receive(w.Next([1]));
            fast.Receive(w.Next([1]));
            fast.TryTake(out _);
            Assert.True(w.Last - fast.LastUsed <= (Rate * InputQueue.MaxWaitSeconds) + 4);
        }
    }

    [Test]
    public void NumbersFarAheadAreRefused()
    {
        var queue = new InputQueue(Rate);
        Assert.False(queue.Receive(Packet(InputQueue.MaxAhead + 1, [1])));
        Assert.False(queue.Receive(Packet(ulong.MaxValue, [1], [1])));
        Assert.Equal((2L, 0UL), (queue.Refused, queue.LastUsed));
        Assert.True(queue.Receive(Packet(2, [1], [2])));
        Assert.SequenceEqual(new byte[] { 1 }, Take(queue));
        Assert.False(queue.Receive(Packet(InputQueue.MaxAhead + 3, [1])));
        Assert.True(queue.Receive(Packet(InputQueue.MaxAhead + 2, [9])));
    }

    [Test]
    public void BadPacketsAreRefusedAsAWhole()
    {
        byte[] good = Packet(9, [1], [2, 2], new byte[SessionMessages.MaxInputBytes]);
        for (int length = 0; length < good.Length; length++)
        {
            var queue = new InputQueue(Rate);
            Assert.False(queue.Receive(good.AsSpan(0, length)), "truncated to " + length);
            Assert.True(queue.IsStanding && Take(queue).Length == 0);
        }

        var nine = new byte[9][];
        Array.Fill(nine, [1]);
        foreach (byte[] bad in new[]
        {
            [.. good, 0], Packet(9), Packet(0), Packet(9, nine), Packet(1, [1], [2]), Packet(0, [1]), Packet(9, Array.Empty<byte>()),
            Packet(9, new byte[SessionMessages.MaxInputBytes + 1]),
        })
        {
            var queue = new InputQueue(Rate);
            Assert.False(queue.Receive(bad));
            Assert.Equal(1L, queue.Refused);
            Assert.Equal(0, Take(queue).Length);
        }

        ulong rng = 3;
        var fuzzed = new InputQueue(Rate);
        for (int i = 0; i < 200_000; i++)
        {
            byte[] bytes = (byte[])good.Clone();
            int changes = 1 + (int)(ReplRng.Next(ref rng) % 4);
            for (int c = 0; c < changes; c++) bytes[(int)(ReplRng.Next(ref rng) % (ulong)bytes.Length)] = (byte)ReplRng.Next(ref rng);
            fuzzed.Receive(bytes.AsSpan(0, (int)(ReplRng.Next(ref rng) % (ulong)(bytes.Length + 1))));
            fuzzed.Receive(bytes);
            if (fuzzed.TryTake(out ReadOnlySpan<byte> input)) Assert.True(input.Length is >= 1 and <= SessionMessages.MaxInputBytes);
        }
    }

    [Test]
    public void TheInputPathDoesNotAllocate()
    {
        var queue = new InputQueue(Rate);
        var writer = new InputWriter();
        var input = new byte[SessionMessages.MaxInputBytes];
        var garbage = new byte[100];
        void Run(int ticks)
        {
            for (int i = 0; i < ticks; i++)
            {
                queue.Receive(writer.Next(input));
                queue.Receive(garbage);
                queue.TryTake(out _);
            }
        }

        Run(100);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Run(10_000);
        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    /// <summary>Large inputs share the packet with fewer older ones, and it always fits a datagram.</summary>
    [Test]
    public void PacketsFitADatagramAtAnySize()
    {
        foreach (int size in new[] { 1, 16, 48, SessionMessages.MaxInputBytes })
        {
            var queue = new InputQueue(Rate);
            var writer = new InputWriter();
            for (int i = 0; i < 100; i++)
            {
                var input = new byte[size];
                Array.Fill(input, (byte)i);
                ReadOnlySpan<byte> packet = writer.Next(input);
                Assert.True(packet.Length <= 512, packet.Length + " bytes");
                Assert.True(i < 8 || packet[9] >= 7, "too few inputs in a packet");
                if (i % 4 == 3) Assert.True(queue.Receive(packet)); // three of four packets are lost
                if (i < 7) continue;
                long repeated = queue.Repeated;
                byte[] got = Take(queue);
                Assert.Equal(size, got.Length);
                if (queue.Repeated == repeated) Assert.Equal((byte)(queue.LastUsed - 1), got[^1]);
            }
        }
    }
}

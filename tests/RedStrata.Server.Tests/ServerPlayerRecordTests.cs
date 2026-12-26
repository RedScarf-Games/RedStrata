using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Hosting;
using RedStrata.Net;
using RedStrata.Replication;
using RedStrata.Replication.Session;
using RedStrata.Testing;
using RedStrata.World;

namespace RedStrata.Server.Tests;

/// <summary>A player whose stored record cannot be used: nobody loses a record in silence, and nobody is locked out by a damaged one.</summary>
public static class ServerPlayerRecordTests
{
    private const string Alice = "alice";
    private const string Codec = "servergame.pos";

    [Test]
    public static void ADamagedRecordIsKeptAsideAndThePlayerStartsAgain()
    {
        byte[][] damaged =
        [
            [],
            [0],
            Record(1, 24)[..^5],
            [1, 0xFF, 0xFF, 0x7F],
            Record(1, 3), // the envelope is fine, the codec throws
        ];
        foreach (byte[] record in damaged)
        {
            using var h = new Rig();
            h.World.WritePlayerRecord(Pid(Alice), record);
            int entities = h.World.Entities.EntityCount;
            Assert.True(h.Join(Alice, 1, out _), "locked out by " + record.Length + " bytes");
            Assert.Equal(entities + 1, h.World.Entities.EntityCount);
            Assert.True(h.World.DamagedPlayers.Contains(Pid(Alice)));
            Assert.Equal(PlayerRecordStatus.Found, h.World.ReadPlayerRecord(Pid(Alice), out byte[]? still));
            Assert.SequenceEqual(record, still!, "untouched until the next save");
            Assert.False(Directory.Exists(h.Aside));

            Assert.True(h.Admitter.TrySaveOnline(out _));
            Assert.True(h.Admitter.TrySaveOnline(out _));
            Assert.Equal(1, Directory.GetFiles(h.Aside).Length);
            h.Admitter.Release(new ConnectionId(1));
            Assert.True(h.Join(Alice, 2, out _), "the new record is good");
            Assert.Equal(1, h.Log.Count("cannot be used"));
        }
    }

    [Test]
    public static void ARecordOfANewerVersionIsLeftAlone()
    {
        byte[] envelope = Record(1, 24);
        envelope[0] = 2;
        foreach (byte[] record in new[] { envelope, Record(2, 24), Record(2, 3) })
        {
            using var h = new Rig();
            h.World.WritePlayerRecord(Pid(Alice), record);
            int entities = h.World.Entities.EntityCount;
            for (int i = 0; i < 3; i++) h.Refuses(Alice, SessionRejectReason.RecordTooNew);
            Assert.Equal(entities, h.World.Entities.EntityCount, "a refused player leaves an entity");
            Assert.True(h.Join("bob", 1, out _));
            Assert.True(h.Admitter.TrySaveOnline(out _));
            Assert.True(h.World.TryReadPlayerRecord(Pid(Alice), out byte[]? still));
            Assert.SequenceEqual(record, still!);
            Assert.Equal(1, h.Log.Count("newer version"));
        }
    }

    [Test]
    public static void APlayerWaitsWhileTheRecordCannotBeRead()
    {
        using var h = new Rig();
        byte[] record = Record(1, 24);
        h.World.WritePlayerRecord(Pid(Alice), record);
        int entities = h.World.Entities.EntityCount;
        string file = Directory.GetFiles(Path.Combine(h.Root, "globals"), "player_*")[0];
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            for (int i = 0; i < 3; i++) h.Refuses(Alice, SessionRejectReason.RecordUnavailable);
            Assert.Equal(entities, h.World.Entities.EntityCount);
            Assert.True(h.Admitter.TrySaveOnline(out _));
            Assert.Equal(1, h.Log.Count("cannot be read right now\n"));
        }

        Assert.True(h.Join(Alice, 1, out _));
        Assert.True(h.Admitter.TrySaveOnline(out _));
        Assert.False(Directory.Exists(h.Aside));
    }

    /// <summary>The check cannot foresee what a codec does in the real world. The player is refused and nothing stays behind.</summary>
    [Test]
    public static void ACodecThatFailsInTheWorldLeavesNoEntity()
    {
        bool fail = false;
        int reads = 0;
        var codecs = new ComponentCodecRegistry();
        codecs.Register(new ComponentCodec<ServerGamePos>(Codec, 1, ComponentCodecFlags.Persistent | ComponentCodecFlags.Replicated,
            static (in ServerGamePos p, ByteWriter w) => w.WriteU32(7),
            (ref ByteReader r, ushort _) =>
            {
                r.ReadU32();
                if (fail && ++reads % 2 == 0) throw new InvalidOperationException("test: no place in this world"); // the second read is the real one
                return default;
            }));
        codecs.Freeze();
        using var h = new Rig(codecs);
        h.World.WritePlayerRecord(Pid(Alice), Record(1, 4));
        int entities = h.World.Entities.EntityCount;
        fail = true;
        for (int i = 0; i < 2; i++) h.Refuses(Alice, SessionRejectReason.RecordUnavailable);
        Assert.Equal(entities, h.World.Entities.EntityCount);
        Assert.Equal(0, h.World.DamagedPlayers.Count);
        fail = false;
        Assert.True(h.Join(Alice, 1, out _));
    }

    [Test]
    public static void NamesThatForgeTextAreRejected()
    {
        using var h = new Rig();
        foreach (string name in new[] { "a\nb", "a\rb", "\0", "a\u001b[2K", "a\u0085b", "a\u2028b", "a\u202Eb", "a\u2066b", "a\u200Fb", "\uFEFFa" })
        {
            Assert.False(h.Join(name, 1, out SessionRejectReason reason), name);
            Assert.Equal(SessionRejectReason.NameRejected, reason);
        }

        foreach (string name in new[] { "Ёжик", "a b", "\U0001F469\u200D\U0001F680", "o\"k" })
        {
            Assert.True(h.Join(name, 1, out _), name);
            h.Admitter.Release(new ConnectionId(1));
        }

        Assert.Equal(1, h.Log.Count("player joined: \"o?k\""));
    }

    private static ulong Pid(string name) => XxHash64.Compute(Encoding.UTF8.GetBytes(name));

    /// <summary>A record with one component of the test game.</summary>
    private static byte[] Record(ushort version, int bytes)
    {
        var w = new ByteWriter();
        w.WriteU8(1);
        w.WriteVarU32(1);
        w.WriteString(Codec);
        w.WriteU16(version);
        w.WriteBlob(new byte[bytes]);
        return w.ToArray();
    }

    /// <summary>A server world and an admitter without a network.</summary>
    private sealed class Rig : ILogSink, IDisposable
    {
        private readonly ServerGameHarness _harness;
        private readonly List<string> _lines = new();

        public Rig(ComponentCodecRegistry? codecs = null)
        {
            Root = ServerGameRig.NewRoot();
            MaterialRegistry materials = ServerGameRig.CreateMaterials(out _);
            HostedWorldOptions options = ServerGameRig.HostedOptions(Root, ServerGameRig.CreateCodecs(), materials) with { Logger = new Logger(this, "world") };
            _harness = new ServerGameHarness(world: options);
            GameServerContext ctx = _harness.Server.Context;
            Admitter = new PlayerAdmitter(ctx.Entities, ctx, Array.Empty<string>(), 4, static () => 0UL, ctx.World, codecs ?? ctx.Codecs, new Logger(this, "test"));
        }

        public string Root { get; }
        public string Aside => Path.Combine(Root, "damaged");
        public HostedWorld World => _harness.Server.Context.World;
        public PlayerAdmitter Admitter { get; }
        public Rig Log => this;

        public bool Join(string name, uint connection, out SessionRejectReason reason) =>
            Admitter.Admit(new ConnectionId(connection), new HelloMessage(0, 0, 0, name), out reason, out _, out _) == SessionAdmission.Admitted;

        public void Refuses(string name, SessionRejectReason expected)
        {
            Assert.False(Join(name, 1, out SessionRejectReason reason));
            Assert.Equal(expected, reason);
        }

        public void Write(LogLevel level, string category, string message, Exception? error) => _lines.Add(message + "\n");

        public int Count(string text) => _lines.FindAll(line => line.Contains(text, StringComparison.Ordinal)).Count;

        public void Dispose()
        {
            _harness.Dispose();
            Directory.Delete(Root, recursive: true);
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Hosting;
using RedStrata.Mcp.Server;
using RedStrata.Net;
using RedStrata.Replication;
using RedStrata.Replication.Session;
using RedStrata.Testing;
using RedStrata.World;

namespace RedStrata.Server.Tests;

/// <summary>What cannot be written costs neither the server, the other players nor the state itself.</summary>
public sealed class ServerUnsavedTests
{
    private const int AutosaveTicks = 20;
    private static readonly Int3 Edited = new(3, 40, 3);

    private readonly RefusingFileSystem _files = new();
    private readonly ServerListSink _log = new();

    /// <summary>One failing record: the server keeps running and saves the others, logs once, and retries.</summary>
    [Test]
    public void ServerUnsavedPlayer_AutosaveContinuesAndRetries()
    {
        using ServerGameHarness h = Open(ServerGameRig.NewRoot());
        Entity alice = Join(h, "alice", 5000);
        Entity bob = Join(h, "bob", 5001);
        Refuse("alice");
        Move(h, alice, 21);
        Move(h, bob, 22);

        StepAndSave(h, AutosaveTicks * 3);

        Assert.Equal(2, h.Server.PlayerCount);
        Assert.Near(22, StoredX(h, "bob"), 0.01);
        Assert.True(h.Server.Context.World.IsPlayerRecordStaged(Pid("alice")), "alice must not be stored yet");
        Assert.Equal(1, _log.Count("alice", LogLevel.Error));
        Assert.Equal(0, _log.Count("bob", LogLevel.Error));

        _files.Refuse = null;
        StepAndSave(h, AutosaveTicks);
        Assert.Near(21, StoredX(h, "alice"), 0.01);

        // A new failure after a success is news again.
        Refuse("alice");
        Move(h, alice, 23);
        StepAndSave(h, AutosaveTicks * 2);
        Assert.Equal(2, _log.Count("alice", LogLevel.Error));
        _files.Refuse = null;
    }

    /// <summary>The world is saved by the autosave whose player record failed.</summary>
    [Test]
    public void ServerUnsavedPlayer_AutosaveStillSavesTheWorld()
    {
        string root = ServerGameRig.NewRoot();
        using ServerGameHarness h = Open(root);
        Join(h, "alice", 5000);
        Refuse("alice");
        Edit(h);
        Assert.True(h.Server.Context.World.UnsavedRegionCount > 0, "precondition: unsaved edit");
        StepAndSave(h, AutosaveTicks);
        Assert.Equal(0, h.Server.Context.World.UnsavedRegionCount);
        _files.Refuse = null;
    }

    /// <summary>A player whose record fails leaves the world, and gets the unsaved state back on return.</summary>
    [Test]
    public void ServerUnsavedPlayer_LeavesAndReturnsWithItsState()
    {
        using ServerGameHarness h = Open(ServerGameRig.NewRoot());
        ServerGameClient first = h.AddClient("alice", 5000);
        ServerGameTests.JoinUntilReady(h, first);
        h.Server.SaveAll(); // an older record is stored
        Entity alice = h.Module.Spawned[0];
        Refuse("alice");
        Move(h, alice, 31);
        Leave(h, first);
        Assert.False(h.Server.Entities.IsAlive(alice), "the entity stayed in the world");
        Assert.Equal(0L, h.Server.ProtocolErrors);
        Assert.True(h.Server.Context.World.IsPlayerRecordStaged(Pid("alice")), "precondition: the stored record is the old one");

        Entity back = Join(h, "alice", 5001);
        Assert.Near(31, h.Server.Entities.Get<ServerGamePos>(back).X, 0.01);
        Assert.Equal(1, _log.Count("alice", LogLevel.Error));

        // The live player owns the state again: an old kept record must not overwrite it.
        Move(h, back, 32);
        _files.Refuse = null;
        StepAndSave(h, AutosaveTicks);
        Assert.Near(32, StoredX(h, "alice"), 0.01);
    }

    /// <summary>The record of a player who left is written by a later autosave.</summary>
    [Test]
    public void ServerUnsavedPlayer_KeptRecordIsWrittenLater()
    {
        using ServerGameHarness h = Open(ServerGameRig.NewRoot());
        ServerGameClient client = h.AddClient("alice", 5000);
        ServerGameTests.JoinUntilReady(h, client);
        Refuse("alice");
        Move(h, h.Module.Spawned[0], 41);
        Leave(h, client);
        StepAndSave(h, AutosaveTicks);
        Assert.True(h.Server.Context.World.IsPlayerRecordStaged(Pid("alice")));

        _files.Refuse = null;
        StepAndSave(h, AutosaveTicks);
        Assert.Near(41, StoredX(h, "alice"), 0.01);
    }

    /// <summary>A player who leaves is saved at once, and only this player: the world waits for its own save.</summary>
    [Test]
    public void ServerUnsavedPlayer_LeavingWritesOnlyTheRecord()
    {
        string root = ServerGameRig.NewRoot();
        MaterialRegistry materials = ServerGameRig.CreateMaterials(out _);
        using var h = new ServerGameHarness(
            world: ServerGameRig.HostedOptions(root, ServerGameRig.CreateCodecs(), materials) with { FileSystem = _files }, autosaveSeconds: 0);
        ServerGameClient alice = h.AddClient("alice", 5000);
        ServerGameTests.JoinUntilReady(h, alice);
        Move(h, h.Module.Spawned[0], 33);
        Edit(h);
        Leave(h, alice);
        Assert.Near(33, StoredX(h, "alice"), 0.01);
        Assert.Equal(1, h.Server.UnsavedRegionCount);
        Assert.Null(h.Server.SaveError);
    }

    /// <summary>More players than are kept may leave at once while the disk is slow. None is dropped.</summary>
    [Test]
    public void ServerUnsavedPlayer_ManyLeaveFasterThanTheDiskWrites()
    {
        using ServerGameHarness h = Open(ServerGameRig.NewRoot());
        PlayerAdmitter admitter = Admitter(h);
        _files.Refuse = static path =>
        {
            Thread.Sleep(2);
            return false;
        };
        for (int i = 0; i < PlayerAdmitter.MaxKeptRecords * 2; i++)
        {
            Admit(admitter, "p" + i);
            admitter.Release(new ConnectionId(1));
        }

        _files.Refuse = null;
        Assert.True(admitter.TrySaveOnline(out _));
        Assert.Equal(0, admitter.KeptRecords);
        Assert.Equal(0, _log.Count("dropped", LogLevel.Error));
        for (int i = 0; i < PlayerAdmitter.MaxKeptRecords * 2; i++)
        {
            Assert.True(h.Server.Context.World.TryReadPlayerRecord(Pid("p" + i), out _), "p" + i);
        }
    }

    /// <summary>Only a bounded number of records is kept; the oldest is dropped and reported.</summary>
    [Test]
    public void ServerUnsavedPlayer_KeptRecordsAreBounded()
    {
        using ServerGameHarness h = Open(ServerGameRig.NewRoot());
        PlayerAdmitter admitter = Admitter(h);
        _files.Refuse = static path => path.Contains("player_", StringComparison.Ordinal);
        for (int i = 0; i <= PlayerAdmitter.MaxKeptRecords; i++)
        {
            Admit(admitter, "p" + i);
            admitter.Release(new ConnectionId(1));
        }

        Assert.Equal(PlayerAdmitter.MaxKeptRecords, admitter.KeptRecords);
        Assert.Equal(1, _log.Count("is dropped", LogLevel.Error));
        Assert.Equal(1, _log.Count("\"p0\" (id " + Pid("p0").ToString("X16") + ") is dropped", LogLevel.Error));
        Assert.False(admitter.TrySaveOnline(out IReadOnlyList<string> unsaved));
        Assert.Equal(PlayerAdmitter.MaxKeptRecords, unsaved.Count);
        Assert.Equal("p64", unsaved[^1]);

        _files.Refuse = null;
        Assert.True(admitter.TrySaveOnline(out unsaved));
        Assert.Equal(0, unsaved.Count);
        Assert.Equal(0, admitter.KeptRecords);
        Assert.False(h.Server.Context.World.TryReadPlayerRecord(Pid("p0"), out _), "p0 was dropped");
        for (int i = 1; i <= PlayerAdmitter.MaxKeptRecords; i++)
        {
            Assert.True(h.Server.Context.World.TryReadPlayerRecord(Pid("p" + i), out _), "p" + i);
        }
    }

    /// <summary>An explicit save tries every player and then reports the ones that failed.</summary>
    [Test]
    public void ServerUnsavedPlayer_ExplicitSaveReports()
    {
        using ServerGameHarness h = Open(ServerGameRig.NewRoot());
        Join(h, "alice", 5000);
        Entity bob = Join(h, "bob", 5001);
        Move(h, bob, 51);
        Edit(h);
        Refuse("alice");
        IOException error = Assert.Throws<IOException>(h.Server.SaveAll);
        Assert.True(error.Message.Contains("alice", StringComparison.Ordinal) && !error.Message.Contains("bob", StringComparison.Ordinal), error.Message);
        Assert.Near(51, StoredX(h, "bob"), 0.01);
        Assert.Equal(0, h.Server.UnsavedRegionCount, "the world is saved all the same");
        Assert.Equal(error.Message, h.Server.SaveError);
        _files.Refuse = null;
        h.Server.SaveAll();
        Assert.Null(h.Server.SaveError);
    }

    /// <summary>
    /// A disk that refuses the world, wholly or at the last file of a save, and recovers later: the server runs on, logs the
    /// failure and the recovery once each, and in the end everything is stored.
    /// </summary>
    [Test]
    public void ServerUnsaved_WorldIsSavedWhenTheDiskRecovers()
    {
        foreach (string part in new[] { "", "manifest" })
        {
            string root = ServerGameRig.NewRoot();
            var log = new ServerListSink();
            var late = new Int3(5, 41, 5);
            BlockStateId stone;
            using (ServerGameHarness h = Open(root, log))
            {
                stone = h.Stone;
                ServerGameClient alice = h.AddClient("alice", 5000);
                ServerGameTests.JoinUntilReady(h, alice);
                StepAndSave(h, AutosaveTicks);
                Assert.Null(h.Server.SaveError);

                bool refused = false;
                _files.Refuse = path => path.Contains(part, StringComparison.Ordinal) && (refused = true);
                Edit(h);
                StepAndSave(h, AutosaveTicks * 2);
                Assert.True(refused, "precondition: the save writes " + part);
                h.Server.Context.World.Voxels.SetBlock(late, stone);
                StepAndSave(h, AutosaveTicks);
                Assert.True(h.Server.SaveError!.Contains("World changes", StringComparison.Ordinal), h.Server.SaveError);
                Assert.True(h.Server.UnsavedRegionCount > 0);
                Assert.Equal(1, log.Count("World changes", LogLevel.Error));

                Leave(h, alice); // saves as well
                Assert.Equal(0L, h.Server.ProtocolErrors);
                Assert.Throws<IOException>(h.Server.SaveAll);
                Assert.Equal(1, log.Count("World changes", LogLevel.Error));
                Assert.Equal(0, log.Count("saved again", LogLevel.Info));

                _files.Refuse = null;
                StepAndSave(h, AutosaveTicks * 2);
                Assert.Null(h.Server.SaveError);
                Assert.Equal(0, h.Server.UnsavedRegionCount);
                Assert.Equal(1, log.Count("the world is saved again", LogLevel.Info));
            }

            Assert.Equal(stone, ServerGameRig.ReadBlock(root, Edited));
            Assert.Equal(stone, ServerGameRig.ReadBlock(root, late));
        }
    }

    /// <summary>Changes that can never be written are reported at the end, and the save directory is free again.</summary>
    [Test]
    public void ServerUnsaved_ShutdownReportsTheWorld()
    {
        string root = ServerGameRig.NewRoot();
        ServerGameHarness h = Open(root);
        Join(h, "alice", 5000);
        Edit(h);
        _files.Refuse = static _ => true;
        IOException error = Assert.Throws<IOException>(h.Server.Shutdown);
        Assert.True(error.Message.Contains("alice", StringComparison.Ordinal)
            && error.Message.Contains("World changes", StringComparison.Ordinal), error.Message);
        Assert.Equal(1, _log.Count("lost at shutdown", LogLevel.Error));
        _files.Refuse = null;
        using ServerGameHarness again = Open(root);
    }

    /// <summary>Shutdown saves the other players and names the lost ones, those who left before included.</summary>
    [Test]
    public void ServerUnsavedPlayer_ShutdownReportsEveryLostRecord()
    {
        string root = ServerGameRig.NewRoot();
        ServerGameHarness h = Open(root);
        ServerGameClient gone = h.AddClient("alice", 5000);
        ServerGameTests.JoinUntilReady(h, gone);
        Join(h, "bob", 5001);
        Entity carol = Join(h, "carol", 5002);
        Move(h, carol, 61);
        Refuse("alice", "bob");
        Leave(h, gone);

        IOException error = Assert.Throws<IOException>(h.Server.Shutdown);
        Assert.True(error.Message.Contains("\"bob\", \"alice\"", StringComparison.Ordinal), error.Message);
        Assert.Equal(1, _log.Count("lost at shutdown", LogLevel.Error));

        _files.Refuse = null;
        using ServerGameHarness again = Open(root);
        Assert.Near(61, StoredX(again, "carol"), 0.01);
    }

    /// <summary>The client of the MCP save tool learns what is missing, but no paths and no text of the exception.</summary>
    [Test]
    public void ServerUnsaved_McpSaveSaysWhatIsMissing()
    {
        string root = ServerGameRig.NewRoot();
        using ServerGameHarness h = Open(root);
        var toolLog = new ServerListSink();
        McpServer mcp = McpWorldRpc.CreateServer(h.Server, toolLog);
        McpSession session = McpWorldRpc.Initialize(mcp);
        const string rest = " The rest stays in memory and the next save tries it again. The reason is in the server log.";
        Assert.Equal((false, "{\"saved\":true}"), Save());

        ServerGameTests.JoinUntilReady(h, h.AddClient("ali\"ce", 5000));
        Edit(h);
        Refuse("ali\"ce");
        Assert.Equal((true, "Not everything was saved. Player records not written: 1 (\"ali?ce\"). The world itself was saved." + rest), Save());
        Assert.Equal(1, toolLog.Count("did not write everything", LogLevel.Error));

        _files.Refuse = static path => !path.Contains("player_", StringComparison.Ordinal) && !path.Contains("manifest", StringComparison.Ordinal);
        h.Server.Context.World.Voxels.SetBlock(new Int3(6, 42, 6), h.Stone);
        Assert.Equal((true, "Not everything was saved. Regions with unwritten changes: 1." + rest), Save());

        for (int i = 0; i < 9; i++) Join(h, "p" + i, (ushort)(5001 + i));
        _files.Refuse = static _ => true;
        (bool failed, string text) = Save();
        Assert.True(failed && text.Contains("Player records not written: 10 (", StringComparison.Ordinal)
            && text.Contains(", and 2 more). Regions with unwritten changes: ", StringComparison.Ordinal), text);
        Assert.False(text.Contains("cannot write", StringComparison.Ordinal) || text.Contains(root, StringComparison.Ordinal), text);

        _files.Refuse = null;
        Assert.Equal((false, "{\"saved\":true}"), Save());

        (bool, string) Save()
        {
            using JsonDocument reply = McpWorldRpc.CallTool(mcp, session, "server.save", "{}");
            return (McpWorldRpc.IsToolError(reply), McpWorldRpc.ToolText(reply));
        }
    }

    /// <summary>An error in the game's code is an incomplete save too. Its text stays in the log.</summary>
    [Test]
    public void ServerUnsaved_McpSaveHidesErrorsOfTheGame()
    {
        HostedWorldOptions world = ServerGameRig.HostedOptions(ServerGameRig.NewRoot(), ServerGameRig.CreateCodecs(), ServerGameRig.CreateMaterials(out _));
        bool broken = false;
        using var h = new ServerGameHarness(world: world with { RegionOf = (_, _) => broken ? throw new InvalidOperationException("secret") : default });
        Join(h, "alice", 5000);
        h.Server.Entities.Add(h.Module.Spawned[0], new PersistentId(7));
        McpServer mcp = McpWorldRpc.CreateServer(h.Server);
        McpSession session = McpWorldRpc.Initialize(mcp);
        broken = true;
        using JsonDocument reply = McpWorldRpc.CallTool(mcp, session, "server.save", "{}");
        Assert.True(McpWorldRpc.IsToolError(reply));
        string text = McpWorldRpc.ToolText(reply);
        Assert.True(text.StartsWith("Not everything was saved. Regions with unwritten changes: ", StringComparison.Ordinal), text);
        Assert.False(text.Contains("secret", StringComparison.Ordinal), text);
        broken = false;
    }

    private static void Edit(ServerGameHarness h)
    {
        h.Server.Context.World.EnsureLoaded(Edited);
        h.Server.Context.World.Voxels.SetBlock(Edited, h.Stone);
    }

    private ServerGameHarness Open(string root, ServerListSink? log = null)
    {
        MaterialRegistry materials = ServerGameRig.CreateMaterials(out _);
        HostedWorldOptions world = ServerGameRig.HostedOptions(root, ServerGameRig.CreateCodecs(), materials) with { FileSystem = _files };
        return new ServerGameHarness(world: world, autosaveSeconds: 1, log: log ?? _log);
    }

    private static Entity Join(ServerGameHarness h, string name, ushort port)
    {
        ServerGameTests.JoinUntilReady(h, h.AddClient(name, port));
        return h.Module.Spawned[^1];
    }

    /// <summary>What a removed component stored for a player stays in the record.</summary>
    [Test]
    public void ServerUnknownPlayerComponent_IsWrittenBack()
    {
        string root = ServerGameRig.NewRoot();
        using (ServerGameHarness h = Open(root))
        {
            Entity alice = Join(h, "alice", 5000);
            h.Server.Context.World.UnknownComponents!.Keep(alice, new UnknownComponent("old:bag", 3, [1, 2, 3]));
            Leave(h, h.Clients[0]);
        }

        using (ServerGameHarness h = Open(root))
        {
            Entity alice = Join(h, "alice", 5000);
            Move(h, alice, 25);
            Leave(h, h.Clients[0]);
            Assert.Near(25, StoredX(h, "alice"), 0.01);
            Assert.True(h.Server.Context.World.TryReadPlayerRecord(Pid("alice"), out byte[]? record));
            var entities = new EntityWorld();
            var unknown = new UnknownComponents(entities);
            Entity copy = entities.Create();
            Assert.True(Players.PlayerRecords.TryApply(entities, copy, ServerGameRig.CreateCodecs(), record, unknown));
            UnknownComponent bag = unknown.Of(copy)[0];
            Assert.Equal(("old:bag", (ushort)3), (bag.Name, bag.Version));
            Assert.SequenceEqual(new byte[] { 1, 2, 3 }, bag.Data);
        }
    }

    /// <summary>Clients cannot read placeholders, so the server names the missing content instead of starting.</summary>
    [Test]
    public void ServerWorldWithRemovedContent_IsRefused()
    {
        string root = ServerGameRig.NewRoot();
        MaterialRegistry materials = ServerGameRig.CreateMaterials(out _);
        using (new HostedWorld(ServerGameRig.HostedOptions(root, ServerGameRig.CreateCodecs(), materials))) { }
        var fewer = new MaterialRegistry();
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            new ServerGameHarness(world: ServerGameRig.HostedOptions(root, null, fewer)));
        Assert.True(error.Message.Contains("test:stone", StringComparison.Ordinal), error.Message);
        using var again = new HostedWorld(ServerGameRig.HostedOptions(root, ServerGameRig.CreateCodecs(), fewer)); // no lock is left
    }

    private static void Leave(ServerGameHarness h, ServerGameClient client)
    {
        int players = h.Server.PlayerCount;
        client.Net.Disconnect(NetReason.Graceful);
        for (int i = 0; i < 300 && h.Server.PlayerCount == players; i++) h.Step();
        Assert.Equal(players - 1, h.Server.PlayerCount);
        StepAndSave(h, 0);
    }

    /// <summary>Steps, then goes on until the save that runs beside the ticks has ended.</summary>
    private static void StepAndSave(ServerGameHarness h, int steps)
    {
        h.Step(steps);
        for (int i = 0; h.Server.Context.World.IsSaving; i++)
        {
            Assert.True(i < 5000, "the save does not end");
            Thread.Sleep(1);
            h.Step();
        }
    }

    private static void Move(ServerGameHarness h, Entity player, double x) =>
        h.Server.Entities.Set(player, new ServerGamePos { X = x, Y = ServerGameRig.Spawn.Y, Z = ServerGameRig.Spawn.Z });

    private void Refuse(params string[] names)
    {
        var files = new List<string>();
        foreach (string name in names) files.Add("player_" + Pid(name).ToString("x16"));
        _files.Refuse = path => files.Exists(file => path.Contains(file, StringComparison.Ordinal));
    }

    private static ulong Pid(string name) => XxHash64.Compute(Encoding.UTF8.GetBytes(name));

    /// <summary>X of the stored record of a player.</summary>
    private static double StoredX(ServerGameHarness h, string name)
    {
        Assert.False(h.Server.Context.World.IsPlayerRecordStaged(Pid(name)), name + " is only in memory");
        Assert.True(h.Server.Context.World.TryReadPlayerRecord(Pid(name), out byte[]? record), "no record of " + name);
        var entities = new EntityWorld();
        Entity entity = entities.Create();
        Assert.True(Players.PlayerRecords.TryApply(entities, entity, ServerGameRig.CreateCodecs(), record));
        return entities.Get<ServerGamePos>(entity).X;
    }

    private PlayerAdmitter Admitter(ServerGameHarness h)
    {
        GameServerContext ctx = h.Server.Context;
        return new PlayerAdmitter(ctx.Entities, ctx, Array.Empty<string>(), 4, static () => 0UL, ctx.World, ctx.Codecs, new Logger(_log, "test"));
    }

    private static void Admit(PlayerAdmitter admitter, string name) =>
        Assert.Equal(SessionAdmission.Admitted, admitter.Admit(new ConnectionId(1), new HelloMessage(0, 0, 0, name), out _, out _, out _));

    /// <summary>Collects log lines.</summary>
    private sealed class ServerListSink : ILogSink
    {
        private readonly List<(LogLevel Level, string Text)> _lines = new();

        public void Write(LogLevel level, string category, string message, Exception? error)
        {
            lock (_lines) _lines.Add((level, message));
        }

        /// <summary>Number of lines of a level that contain a text.</summary>
        public int Count(string text, LogLevel level)
        {
            lock (_lines) return _lines.FindAll(l => l.Level == level && l.Text.Contains(text, StringComparison.Ordinal)).Count;
        }
    }
}

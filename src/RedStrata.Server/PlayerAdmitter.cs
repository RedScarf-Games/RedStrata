using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Hosting;
using RedStrata.Net;
using RedStrata.Replication.Session;
using RedStrata.Server.Players;

namespace RedStrata.Server;

/// <summary>
/// Admits clients on hello: ban and capacity checks, player entity spawn or reuse,
/// and NetId assignment. Sessions call this through <see cref="ISessionAdmitter"/>.
/// </summary>
public sealed class PlayerAdmitter : ISessionAdmitter
{
    /// <summary>Longest accepted player name in UTF-8 bytes, up to <see cref="SessionMessages.MaxNameBytes"/>.</summary>
    public int MaxNameBytes { get; init; } = GameServerOptions.DefaultMaxNameBytes;

    /// <summary>Tells where a connection comes from. Null: <see cref="JoinRequest"/> has no address and no binding.</summary>
    internal NetServer? Net { get; init; }

    /// <summary>Removes a player whose place another connection takes, and must call <see cref="Release"/>. Null: only that is called.</summary>
    internal Action<ConnectionId, SessionRejectReason>? Dismiss { get; init; }

    /// <summary>Ticks after which a player whose login is not decided is refused.</summary>
    internal ulong LoginTicks { get; init; } = ulong.MaxValue;

    /// <summary>
    /// Most records of players who left that are kept in memory because they could not be written. One more drops the
    /// oldest, which is logged. Bounds the memory to 4 MiB.
    /// </summary>
    public const int MaxKeptRecords = 64;

    private readonly EntityWorld _entities;
    private readonly GameServerContext _ctx;
    private readonly HashSet<string> _bans;
    private readonly int _maxPlayers;
    private readonly Func<ulong> _tick;
    private readonly Logger _log;
    private readonly HostedWorld _world;
    private readonly ComponentCodecRegistry _codecs;
    private readonly Dictionary<ConnectionId, (Entity Entity, ulong Pid, string Name)> _players = new();
    private readonly Dictionary<ulong, ConnectionId> _online = new();

    /// <summary>Connections whose login the game has not decided, and since when.</summary>
    private readonly Dictionary<ConnectionId, (Task<JoinDecision> Answer, ulong Since)> _waiting = new();

    /// <summary>
    /// Players who left and whose record is not on disk yet, oldest first. The world holds the records. A player who is online
    /// is never in here.
    /// </summary>
    private readonly List<(ulong Pid, string Name)> _kept = new();

    /// <summary>Players online whose state could not be encoded for the last save.</summary>
    private readonly HashSet<ulong> _unencodable = new();

    /// <summary>Players, online or kept, whose last write failed. Their failure is already logged.</summary>
    private readonly HashSet<ulong> _failing = new();

    /// <summary>Players who could not join because of their stored record. Each has a record, so this does not grow without end.</summary>
    private readonly HashSet<ulong> _refused = new();

    /// <summary>Creates an admitter.</summary>
    /// <param name="entities">Entity world the players live in.</param>
    /// <param name="ctx">Context providing the spawn hook.</param>
    /// <param name="banList">Banned player names (case-insensitive).</param>
    /// <param name="maxPlayers">Maximum simultaneous players.</param>
    /// <param name="tick">Source of the current server tick.</param>
    /// <param name="world">Hosted world that stores player records.</param>
    /// <param name="codecs">Component codecs used to save and restore player state.</param>
    /// <param name="log">Optional logger for join events.</param>
    public PlayerAdmitter(EntityWorld entities, GameServerContext ctx,
        IReadOnlyList<string> banList, int maxPlayers, Func<ulong> tick,
        HostedWorld world, ComponentCodecRegistry codecs, Logger log = default)
    {
        _log = log;
        _world = world;
        _codecs = codecs;
        _entities = entities;
        _ctx = ctx;
        _bans = new HashSet<string>(banList, StringComparer.OrdinalIgnoreCase);
        _maxPlayers = maxPlayers;
        _tick = tick;
    }

    /// <summary>Number of admitted players.</summary>
    public int Count => _players.Count;

    /// <summary>Returns the entity of an admitted connection.</summary>
    public bool TryGetEntity(ConnectionId connection, out Entity entity)
    {
        if (_players.TryGetValue(connection, out var p)) { entity = p.Entity; return true; }
        entity = default;
        return false;
    }

    /// <summary>Returns the admitted player name of a connection.</summary>
    public bool TryGetName(ConnectionId connection, out string name)
    {
        if (_players.TryGetValue(connection, out var p)) { name = p.Name; return true; }
        name = string.Empty;
        return false;
    }

    /// <summary>Iterates admitted connections for per-tick work.</summary>
    public IEnumerable<ConnectionId> Connections => _players.Keys;

    /// <summary>Records of players who left that are kept in memory until they can be written.</summary>
    public int KeptRecords => _kept.Count;

    /// <summary>
    /// Releases a connection: starts to save the player record, without waiting for the disk, and destroys the player entity.
    /// A record that cannot be written is kept in memory for the next save or for the player's return, up to
    /// <see cref="MaxKeptRecords"/>.
    /// </summary>
    public void Release(ConnectionId connection)
    {
        _waiting.Remove(connection);
        if (!_players.Remove(connection, out var p)) return;
        _log.Info("player left: " + PlayerNames.Quoted(p.Name) + " conn " + connection.Value);
        _online.Remove(p.Pid);
        _unencodable.Remove(p.Pid);
        RaiseLeft(p.Entity); // before the record is made, so it has what the game changes
        if (_entities.IsAlive(p.Entity))
        {
            bool staged = TryStage(p.Pid, p.Name, p.Entity);
            _entities.Destroy(p.Entity);
            if (!staged) Drop(p.Pid, p.Name, "it is not a valid record"); // neither a later save nor the player's return could use it
        }

        if (_world.IsPlayerRecordStaged(p.Pid)) Keep(p.Pid, p.Name);
        else _failing.Remove(p.Pid);
        _world.BeginSavePlayers();
    }

    /// <summary>Tells the game. What it throws must not keep the player in the world or lose the record.</summary>
    private void RaiseLeft(Entity entity)
    {
        try
        {
            _ctx.RaisePlayerLeft(entity);
        }
        catch (Exception ex)
        {
            _log.Error("a handler of PlayerLeft failed: " + ex.Message);
        }
    }

    /// <summary>
    /// Hands the record of every admitted player to the world, which is about to copy itself for a commit
    /// (<see cref="HostedWorld.Capturing"/>). The result is told by <see cref="Settle"/>.
    /// </summary>
    public void StageOnline()
    {
        _unencodable.Clear();
        foreach (var p in _players.Values)
        {
            if (_entities.IsAlive(p.Entity) && !TryStage(p.Pid, p.Name, p.Entity)) _unencodable.Add(p.Pid);
        }
    }

    /// <summary>
    /// Writes the record of every admitted player and the kept records of players who left, and waits for the disk. Every
    /// record is tried. A player's failure is logged once and tried again by every later save.
    /// </summary>
    /// <param name="unsaved">Names of the players whose records could not be written.</param>
    /// <returns>True when all were written.</returns>
    public bool TrySaveOnline(out IReadOnlyList<string> unsaved)
    {
        StageOnline();
        _world.SavePlayers();
        return Settle(out unsaved);
    }

    /// <summary>Takes note of the outcome of a save that has ended: logs changes and lets go of the kept records that are on disk.</summary>
    /// <param name="unsaved">Names of the players whose records could not be written.</param>
    /// <returns>True when none failed.</returns>
    public bool Settle(out IReadOnlyList<string> unsaved)
    {
        List<string>? failed = null;
        foreach (var p in _players.Values)
        {
            if (_unencodable.Contains(p.Pid) || HasFailed(p.Pid, p.Name)) (failed ??= new()).Add(p.Name);
        }

        int left = 0;
        for (int i = 0; i < _kept.Count; i++)
        {
            var record = _kept[i];
            if (HasFailed(record.Pid, record.Name)) (failed ??= new()).Add(record.Name);
            if (_world.IsPlayerRecordStaged(record.Pid)) _kept[left++] = record;
        }
        _kept.RemoveRange(left, _kept.Count - left);

        unsaved = failed is null ? Array.Empty<string>() : failed;
        return failed is null;
    }

    private bool HasFailed(ulong pid, string name)
    {
        if (_world.PlayerSaveError(pid) is { } error)
        {
            LogFailure(pid, name, error);
            return true;
        }

        if (!_world.IsPlayerRecordStaged(pid) && _failing.Remove(pid))
        {
            _log.Info("player record of " + PlayerNames.Quoted(name) + " is saved again");
        }
        return false;
    }

    /// <summary>Encodes the record of a live player and hands it to the world.</summary>
    private bool TryStage(ulong pid, string name, Entity entity)
    {
        try
        {
            _world.StagePlayerRecord(pid, PlayerRecords.Encode(_entities, entity, _codecs, _world.UnknownComponents));
            return true;
        }
        catch (Exception ex)
        {
            LogFailure(pid, name, ex.Message); // a codec of the game failed for this player; the others still save
            return false;
        }
    }

    private void LogFailure(ulong pid, string name, string error)
    {
        if (!_failing.Add(pid)) return;
        _log.Error("player record of " + PlayerNames.Quoted(name) + " cannot be saved, every save tries it again: " + error);
    }

    /// <summary>Remembers a player who left until the record is on disk, dropping the oldest one when there are too many.</summary>
    private void Keep(ulong pid, string name)
    {
        if (_kept.Count >= MaxKeptRecords)
        {
            // Many may have left at once, faster than the disk writes: wait for it before giving up a record.
            foreach (var record in _kept)
            {
                if (_world.PlayerSaveError(record.Pid) is not null) continue;
                _world.SavePlayers();
                Settle(out _);
                break;
            }
        }

        if (_kept.Count >= MaxKeptRecords)
        {
            _world.ForgetStagedPlayerRecord(_kept[0].Pid);
            Drop(_kept[0].Pid, _kept[0].Name, "more than " + MaxKeptRecords + " unsaved records");
            _kept.RemoveAt(0);
        }
        if (_world.IsPlayerRecordStaged(pid)) _kept.Add((pid, name));
    }

    private void Drop(ulong pid, string name, string reason)
    {
        _failing.Remove(pid);
        _log.Error("unsaved player record of " + PlayerNames.Quoted(name) + " (id " + pid.ToString("X16") + ") is dropped: " + reason);
    }

    private int IndexOfKept(ulong pid)
    {
        for (int i = 0; i < _kept.Count; i++)
        {
            if (_kept[i].Pid == pid) return i;
        }
        return -1;
    }

    /// <summary>
    /// Finds the record a player continues with; null is a fresh start. Returns false when the player must not join now,
    /// because the next save would replace a record that is intact: it cannot be read at the moment, or a newer version of the
    /// game wrote it.
    /// </summary>
    private bool TryFindRecord(ulong pid, string name, out byte[]? record, out SessionRejectReason reason)
    {
        reason = SessionRejectReason.None;
        string? problem;
        int kept = IndexOfKept(pid);
        if (kept >= 0)
        {
            // The world returns the kept record as long as it is newer than the stored one.
            if (_world.ReadPlayerRecord(pid, out record) == PlayerRecordStatus.Found && record is not null
                && PlayerRecords.Check(_codecs, record, out problem) != PlayerRecordFault.None && _world.IsPlayerRecordStaged(pid))
            {
                _kept.RemoveAt(kept);
                _world.ForgetStagedPlayerRecord(pid);
                Drop(pid, name, problem!);
            }
        }

        if (_world.ReadPlayerRecord(pid, out record) == PlayerRecordStatus.Unreadable)
        {
            reason = SessionRejectReason.RecordUnavailable;
            LogRefusal(pid, name, "the stored record cannot be read right now");
            return false;
        }

        if (record is null) return true; // a new player, or a damaged file, which the next write moves aside
        switch (PlayerRecords.Check(_codecs, record, out problem))
        {
            case PlayerRecordFault.Newer:
                reason = SessionRejectReason.RecordTooNew;
                LogRefusal(pid, name, "the stored record is from a newer version of the game: " + problem);
                record = null;
                return false;
            case PlayerRecordFault.Damaged:
                _world.MarkPlayerRecordDamaged(pid, problem!);
                record = null;
                return true;
            default:
                return true;
        }
    }

    /// <summary>Logged once per player until the player can join, because clients try again.</summary>
    private void LogRefusal(ulong pid, string name, string reason)
    {
        if (_refused.Add(pid)) _log.Error("player " + PlayerNames.Quoted(name) + " cannot join: " + reason);
    }

    private bool IsAllowed(string name) =>
        name.Length > 0 && Encoding.UTF8.GetByteCount(name) <= MaxNameBytes && PlayerNames.IsPlain(name);

    /// <inheritdoc />
    public SessionAdmission Admit(ConnectionId connection, in HelloMessage hello, out SessionRejectReason reason, out uint netId, out ulong serverTick)
    {
        serverTick = _tick();
        netId = 0;
        string name = hello.Name ?? string.Empty;
        if (!TryDecide(connection, name, hello.Login, out JoinDecision decision, out reason)) return SessionAdmission.Refused;
        if (decision.Later is { } answer)
        {
            if (!_waiting.TryGetValue(connection, out var wait)) _waiting.Add(connection, wait = (answer, serverTick));
            if (!answer.IsCompleted)
            {
                if (serverTick - wait.Since < LoginTicks) return SessionAdmission.Waiting;
                _waiting.Remove(connection);
                _log.Warn("player " + PlayerNames.Quoted(name) + " cannot join: the game did not decide in time");
                reason = SessionRejectReason.LoginTimeout;
                return SessionAdmission.Refused;
            }

            _waiting.Remove(connection);
            decision = answer.GetAwaiter().GetResult(); // throws what the task threw
        }

        return Enter(connection, name, in decision, out reason, out netId) ? SessionAdmission.Admitted : SessionAdmission.Refused;
    }

    /// <summary>Checks the name and asks the game, or gives the answer that the game still owes.</summary>
    private bool TryDecide(ConnectionId connection, string name, ReadOnlyMemory<byte> login, out JoinDecision decision, out SessionRejectReason reason)
    {
        decision = default;
        reason = SessionRejectReason.None;
        if (_waiting.TryGetValue(connection, out var wait))
        {
            decision = JoinDecision.Wait(wait.Answer);
            return true;
        }

        if (!IsAllowed(name) || _players.ContainsKey(connection))
        {
            reason = SessionRejectReason.NameRejected;
            return false;
        }
        if (_bans.Contains(name)) { reason = SessionRejectReason.Banned; return false; }

        if (_ctx.AdmitPlayer is { } admit)
        {
            NetAddress address = default;
            ReadOnlyMemory<byte> binding = default;
            if (Net is not null && !Net.TryGetPeer(connection, out address, out binding))
            {
                reason = SessionRejectReason.LoginRefused; // gone already
                return false;
            }

            decision = admit(new JoinRequest(name, login, binding, connection, address));
        }
        else
        {
            // Without a login the id is a hash of the name. Insecure, as any name can be claimed.
            decision = JoinDecision.Accept(XxHash64.Compute(Encoding.UTF8.GetBytes(name)));
        }

        return true;
    }

    /// <summary>Lets an accepted player into the world, or says why not.</summary>
    private bool Enter(ConnectionId connection, string name, in JoinDecision decision, out SessionRejectReason reason, out uint netId)
    {
        netId = 0;
        reason = decision.Reason;
        if (!decision.Accepted) return false;
        ulong pid = decision.PlayerId;
        if (decision.Name is { } given && given != name)
        {
            name = given;
            if (!IsAllowed(name)) { reason = SessionRejectReason.NameRejected; return false; }
            if (_bans.Contains(name)) { reason = SessionRejectReason.Banned; return false; }
        }

        bool online = _online.TryGetValue(pid, out ConnectionId old);
        if (_ctx.SpawnPlayer is null || (online && !decision.Replaces))
        {
            reason = SessionRejectReason.NameRejected;
            return false;
        }

        if (!online && _players.Count >= _maxPlayers)
        {
            reason = SessionRejectReason.ServerFull;
            return false;
        }

        if (online)
        {
            _log.Info("player " + PlayerNames.Quoted(name) + " joins again over conn " + connection.Value + ", conn " + old.Value + " ends");
            Dismiss?.Invoke(old, SessionRejectReason.Replaced);
            Release(old); // the record of the old one is staged now, and the new one goes on with it
        }

        // Before the spawn: a player who is refused leaves nothing behind.
        if (!TryFindRecord(pid, name, out byte[]? record, out reason)) return false;
        Entity entity = _ctx.SpawnPlayer(new PlayerJoin(name, connection) { PlayerId = pid });
        try
        {
            if (record is not null) PlayerRecords.TryApply(_entities, entity, _codecs, record, _world.UnknownComponents);
        }
        catch (Exception ex)
        {
            // The record passed the check, so it is not damaged. It stays, and the player can try again.
            RaiseLeft(entity);
            if (_entities.IsAlive(entity)) _entities.Destroy(entity);
            reason = SessionRejectReason.RecordUnavailable;
            LogRefusal(pid, name, "the stored record cannot be applied: " + ex.Message);
            return false;
        }

        netId = _ctx.Replicate(entity);
        _players[connection] = (entity, pid, name);
        _online.Add(pid, connection);
        _refused.Remove(pid);
        int kept = IndexOfKept(pid);
        if (kept >= 0) _kept.RemoveAt(kept); // the live player carries the state from here on
        _log.Info("player joined: " + PlayerNames.Quoted(name) + " conn " + connection.Value + " id " + pid.ToString("X16") + " (" + _players.Count + "/" + _maxPlayers + ")");
        return true;
    }
}

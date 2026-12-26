using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Net;
using RedStrata.Net.Transport;
using RedStrata.Replication;
using RedStrata.Replication.Chunks;
using RedStrata.Replication.Session;
using RedStrata.World;

namespace RedStrata.Server;

public sealed partial class GameServer
{
    /// <summary>Entities that were too large to be sent, see <see cref="GameServerContext.Replicate"/>.</summary>
    public long OversizedEntities => _replicator.OversizedEntities;

    /// <summary>Advances the server by one tick: posted actions, network, intents, inputs, world, replication and streaming.</summary>
    public void Step()
    {
        if (_disposed) return;
        RunPosted();
        if (_disposed) return; // an action may stop the server
        _net.Update();
        while (_net.Poll(out NetEvent ev))
        {
            HandleNetEvent(ev);
        }

        DecideLogins();
        PumpIntents();
        for (int i = 0; i < _kicks.Count; i++) Dismiss(_kicks[i].Link, _kicks[i].Reason); // a handler of PlayerLeft may add one
        _kicks.Clear();
        IsPaused = _ctx.PauseWorld?.Invoke() ?? false;
        TakeInputs();

        _focus.Clear();
        foreach (var conn in _admitter.Connections)
        {
            if (_admitter.TryGetEntity(conn, out Entity e))
            {
                Double3 p = _ctx.PositionOf(e);
                _focus.Add(p);
                // Make the player's column resident before physics runs, so it does not fall through air.
                _ctx.EnsureLoaded(new Int3((int)Math.Floor(p.X), (int)Math.Floor(p.Y), (int)Math.Floor(p.Z)));
            }
        }
        _world.SetFocus(_focus);
        if (IsPaused) _world.TickPaused();
        else _world.Tick();
        _ctx.ReplicateNew();
        _replicator.Tick();

        foreach (var link in _links.Values)
        {
            var session = link.Session;
            Double3 pos = Double3.Zero;
            uint netId = 0;
            bool ready = false;
            if (_admitter.TryGetEntity(session.Connection, out Entity entity) && session.IsReady)
            {
                pos = _ctx.PositionOf(entity);
                netId = _world.Entities.Get<NetId>(entity).Value;
                ready = true;
            }
            session.Tick(WorldLayout.ChunkOf((int)Math.Floor(pos.X), (int)Math.Floor(pos.Z)));
            if (!ready || link.Dropping) continue;

            link.View.Position = pos;
            link.View.OwnerNetId = netId;
            link.View.LastInput = session.Inputs.LastUsed; // the world just advanced with it
            link.View.InputsWaiting = session.Inputs.Waiting;
            link.View.IntentsTaken = session.IntentsTaken;
            _writer.Reset();
            if (_replicator.Build(link.View, _writer, _byteBudget) > 0)
            {
                session.SendEntityUpdate(_writer.WrittenSpan);
            }
            else if (link.View.Unresponsive)
            {
                link.Dropping = true;
                _log.Warn("connection " + session.Connection.Value + " confirms no despawns, disconnecting it");
                ProtocolErrors++;
                _net.Disconnect(session.Connection, NetReason.ProtocolError);
            }
        }

        while (_replicator.TryTakeOversized(out uint large, out int bytes))
        {
            _log.Warn("entity " + large + " does not fit an entity packet of " + _byteBudget + " with " + bytes
                + " bytes: what does not fit arrives in parts or not at all");
        }

        if (_discovery is not null)
        {
            _discovery.ServerName = _opts.Name;
            _discovery.PlayerCount = (ushort)_admitter.Count;
            _discovery.MaxPlayers = (ushort)_opts.MaxPlayers;
            _discovery.Update();
        }

        _tick++;
        bool due = _opts.AutosaveSeconds > 0 && _tick % (ulong)(_opts.AutosaveSeconds * _opts.TickRate) == 0;
        if ((due || _saveAsked) && !_autosaving) // else the disk is slower than the interval: leave it time for other writes
        {
            _saveAsked = false;
            BeginAutosave();
        }
        if (_world.IsSaving)
        {
            _saveBegun = true; // also one that a failed write of leaving regions caused
        }
        else if (_saveBegun)
        {
            _saveBegun = false;
            _autosaving = false;
            SettleSave(null, out _); // what fails is logged and stays in memory for the next save
        }
        _net.Update();
        _opts.AfterStep?.Invoke(this);
    }

    /// <summary>Runs what other threads posted before this step. What an action posts itself waits for the next one.</summary>
    private void RunPosted()
    {
        for (int left = _posted.Count; left > 0 && !_disposed && _posted.TryDequeue(out Action? action); left--)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                _log.Error("a posted action failed: " + ex.Message);
            }
        }
    }

    /// <summary>Looks whether the game has decided about the players it let wait.</summary>
    private void DecideLogins()
    {
        foreach (var link in _links.Values)
        {
            if (!link.Session.IsDeciding || link.Dropping) continue;
            try
            {
                link.Session.Decide();
                if (link.Session.IsReady) Joined(link);
            }
            catch (Exception ex)
            {
                _log.Error("login of connection " + link.Session.Connection.Value + " failed: " + ex.Message);
                ProtocolErrors++;
                link.Dropping = true;
                _net.Disconnect(link.Session.Connection, NetReason.ProtocolError);
            }
        }
    }

    private void Joined(ConnectionLink link)
    {
        if (!_admitter.TryGetEntity(link.Session.Connection, out Entity player)) return;
        _byPlayer[player] = link;
        _ctx.RaisePlayerJoined(player);
    }

    /// <summary>Takes the player out of the world at once. The connection stays a moment, so that the client gets the reason.</summary>
    private void Dismiss(ConnectionLink link, SessionRejectReason reason)
    {
        ConnectionId connection = link.Session.Connection;
        if (!_admitter.TryGetEntity(connection, out Entity player)) return; // left meanwhile
        _log.Info("connection " + connection.Value + " is ended: " + reason);
        _byPlayer.Remove(player);
        link.Session.End(reason);
        _admitter.Release(connection);
        _saveBegun = true;
    }

    private void Dismiss(ConnectionId connection, SessionRejectReason reason)
    {
        if (_links.TryGetValue(connection, out ConnectionLink? link)) Dismiss(link, reason);
    }

    /// <inheritdoc />
    bool IServerLink.Kick(Entity player, SessionRejectReason reason)
    {
        if (!_byPlayer.TryGetValue(player, out ConnectionLink? link)) return false;
        _kicks.Add((link, reason));
        return true;
    }

    private void HandleNetEvent(in NetEvent ev)
    {
        try
        {
            DispatchNetEvent(in ev);
        }
        catch (Exception ex)
        {
            // One misbehaving connection must not take the server down: log, drop that client, keep ticking.
            _log.Error("net event " + ev.Type + " on connection " + ev.Connection.Value + " failed: " + ex.Message);
            ProtocolErrors++;
            if (ev.Type != NetEventType.Disconnected)
            {
                _net.Disconnect(ev.Connection, NetReason.ProtocolError);
            }
        }
    }

    private void DispatchNetEvent(in NetEvent ev)
    {
        switch (ev.Type)
        {
            case NetEventType.Connected:
            {
                var view = new ClientView();
                var port = new ServerEntityPort(view);
                int radius = _opts.ViewRadiusChunks + GameServerOptions.ViewMarginChunks;
                var streamer = new ChunkStreamer(_world.Voxels, new ChunkStreamerOptions
                {
                    ViewRadius = radius,
                    UnloadRadius = radius + GameServerOptions.UnloadHysteresisChunks,
                    IsKnown = IsKnown,
                });
                var descriptor = new SessionDescriptor(_opts.NetConfig.ProtocolVersion, _contentHash, _codecs.SchemaHash,
                    (uint)_opts.TickRate, _opts.HostedWorld.Seed);
                var session = new ServerSession(_net, ev.Connection, streamer, descriptor, port, _admitter);
                _links[ev.Connection] = new ConnectionLink(session, view, port);
                session.HandleEvent(in ev);
                break;
            }
            case NetEventType.Disconnected:
                if (_links.Remove(ev.Connection, out ConnectionLink? gone))
                {
                    if (_admitter.TryGetEntity(ev.Connection, out Entity leaving)) _byPlayer.Remove(leaving);
                    try
                    {
                        gone.Session.HandleEvent(in ev);
                        _log.Info("connection " + ev.Connection.Value + " closed: " + ev.Reason);
                        if (ev.Reason == NetReason.Timeout)
                        {
                            LogTimeoutDiagnostics(ev.Connection);
                        }
                    }
                    finally
                    {
                        _admitter.Release(ev.Connection); // the player leaves the world in any case
                    }
                    _saveBegun = true; // only of this player: the world follows with the next autosave
                }
                break;
            default:
                if (_links.TryGetValue(ev.Connection, out ConnectionLink? link))
                {
                    bool joined = link.Session.IsReady;
                    link.Session.HandleEvent(in ev);
                    if (!joined && link.Session.IsReady) Joined(link);
                }
                break;
        }
    }

    /// <inheritdoc />
    bool IServerLink.TrySend(Entity player, byte type, ReadOnlySpan<byte> body)
    {
        if (!_byPlayer.TryGetValue(player, out ConnectionLink? link) || link.Dropping) return false;
        _message.Reset();
        _message.WriteU8(SessionMessages.TypeMessage);
        _message.WriteU8(type);
        _message.WriteBytes(body);
        return link.Session.SendMessage(_message.WrittenSpan);
    }

    private void PumpIntents()
    {
        foreach (var link in _links.Values)
        {
            var session = link.Session;
            for (int i = 0; i < _opts.IntentsPerTick; i++)
            {
                if (!session.TryTakeIntent(out byte[] raw)) break;
                if (raw.Length < 2)
                {
                    Dropped++;
                    continue;
                }
                if (!_admitter.TryGetEntity(session.Connection, out Entity player))
                {
                    Dropped++;
                    continue;
                }
                try
                {
                    if (!_ctx.TryDispatch(player, raw[1], raw.AsSpan(2)))
                    {
                        Dropped++;
                    }
                }
                catch (WireFormatException)
                {
                    Malformed++;
                }
                catch (Exception ex)
                {
                    _log.Error("intent from connection " + session.Connection.Value + " failed: " + ex.Message);
                    ProtocolErrors++;
                    _net.Disconnect(session.Connection, NetReason.ProtocolError);
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Gives each player exactly one input for this tick, or none while the player stands. While the world stands the inputs are used up all the
    /// same: the client then sees that they moved nothing, and both sides go on counting the same steps.
    /// </summary>
    private void TakeInputs()
    {
        if (_ctx.Input is not { } handler) return;
        foreach (var link in _links.Values)
        {
            var session = link.Session;
            if (!session.IsReady || !_admitter.TryGetEntity(session.Connection, out Entity player)) continue;
            session.Inputs.TryTake(out ReadOnlySpan<byte> input);
            if (IsPaused) continue;
            try
            {
                handler(player, input);
            }
            catch (WireFormatException)
            {
                Malformed++;
            }
            catch (Exception ex)
            {
                _log.Error("input from connection " + session.Connection.Value + " failed: " + ex.Message);
                ProtocolErrors++;
                _net.Disconnect(session.Connection, NetReason.ProtocolError);
            }
        }
    }

    /// <summary>True when the chunk shows its saved state. A damaged region shows natural terrain and takes no edits.</summary>
    private bool IsKnown(ChunkPos pos)
    {
        RegionPos region = WorldLayout.RegionOfChunk(pos);
        return _world.IsRegionResident(region) || _world.Quarantined.Contains(region);
    }

    /// <summary>Logs transport counters and receive-loop counters for a connection closed by timeout.</summary>
    private void LogTimeoutDiagnostics(ConnectionId id)
    {
        ConnectionStats st = _net.GetStats(id);
        _log.Info("timeout diagnostics connection " + id.Value
            + ": packetsReceived=" + st.PacketsReceived
            + " droppedBad=" + st.DroppedBad
            + " droppedAuth=" + st.DroppedAuth
            + " droppedReplay=" + st.DroppedReplay
            + " msSinceLastReceive=" + (_net.NowMs - st.LastReceiveMs)
            + " rxCapHits=" + _net.ReceiveCapHits
            + " rxSaturationExits=" + _net.ReceiveSaturationExits
            + " droppedDatagrams=" + _net.DroppedDatagrams
            + " routeMisses=" + _net.RouteMisses
            + " socketErrors=" + _net.SocketReceiveErrors
            + " socketOversize=" + _net.SocketOversizeDrops
            + " connections=" + _net.Connections);
    }
}

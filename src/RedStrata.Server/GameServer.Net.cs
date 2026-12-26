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

    /// <summary>Advances the server by one tick: network, intents, inputs, world, replication and streaming.</summary>
    public void Step()
    {
        if (_disposed) return;
        _net.Update();
        while (_net.Poll(out NetEvent ev))
        {
            HandleNetEvent(ev);
        }

        PumpIntents();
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
        _world.Tick();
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
        if (_opts.AutosaveSeconds > 0 && _tick % (ulong)(_opts.AutosaveSeconds * _opts.TickRate) == 0)
        {
            if (!_autosaving) BeginAutosave(); // else the disk is slower than the interval: leave it time for other writes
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
                    if (!joined && link.Session.IsReady && _admitter.TryGetEntity(ev.Connection, out Entity player))
                    {
                        _byPlayer[player] = link;
                        _ctx.RaisePlayerJoined(player);
                    }
                }
                break;
        }
    }

    /// <inheritdoc />
    bool IPlayerLink.TrySend(Entity player, byte type, ReadOnlySpan<byte> body)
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

    /// <summary>Gives each player exactly one input for this tick, or none while the player stands.</summary>
    private void TakeInputs()
    {
        if (_ctx.Input is not { } handler) return;
        foreach (var link in _links.Values)
        {
            var session = link.Session;
            if (!session.IsReady || !_admitter.TryGetEntity(session.Connection, out Entity player)) continue;
            session.Inputs.TryTake(out ReadOnlySpan<byte> input);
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

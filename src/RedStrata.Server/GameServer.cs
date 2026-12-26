using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Hosting;
using RedStrata.Net;
using RedStrata.Net.Discovery;
using RedStrata.Net.Handshake;
using RedStrata.Replication;
using RedStrata.Replication.Chunks;
using RedStrata.Replication.Session;
using RedStrata.Server.Players;
using RedStrata.World;

namespace RedStrata.Server;

/// <summary>
/// Authoritative game server: owns the hosted world, replication and client sessions,
/// and runs a fixed-rate tick loop. Call <see cref="Step"/> directly or <see cref="Run"/>.
/// The socket is not owned and is not disposed.
/// </summary>
public sealed partial class GameServer : IDisposable, IServerLink
{
    /// <summary>What a datagram holds beside one message: packet header, seal and frame header are 51 bytes.</summary>
    private const int PacketOverheadBytes = 64;

    private readonly GameServerOptions _opts;
    private readonly Logger _log;
    private readonly GameServerContext _ctx;
    private readonly ComponentCodecRegistry _codecs;
    private readonly HostedWorld _world;
    private readonly EntityReplicator _replicator;
    private readonly int _byteBudget;
    private readonly ulong _contentHash;
    private readonly NetServer _net;
    private readonly PlayerAdmitter _admitter;
    private readonly LanDiscoveryResponder? _discovery;
    private readonly ByteWriter _writer = new(4096);

    /// <summary>For messages of the game, which a system may send at any time.</summary>
    private readonly ByteWriter _message = new(256);
    private readonly Dictionary<ConnectionId, ConnectionLink> _links = new();
    private readonly Dictionary<Entity, ConnectionLink> _byPlayer = new();
    private readonly List<Double3> _focus = new();
    private readonly List<(ConnectionLink Link, SessionRejectReason Reason)> _kicks = new();
    private readonly ConcurrentQueue<Action> _posted = new();
    private volatile bool _saveAsked;
    private ulong _tick;
    private bool _worldSaveFails;

    /// <summary>A save was started whose outcome is not noted yet.</summary>
    private bool _saveBegun;
    private bool _autosaving;
    private volatile bool _disposed;

    /// <summary>Creates the server, runs module registration and wires all subsystems.</summary>
    /// <param name="opts">Server options.</param>
    /// <param name="socket">Datagram socket. Not owned by the server.</param>
    /// <param name="clock">Monotonic millisecond clock.</param>
    /// <param name="modules">Game modules, registered in order.</param>
    /// <param name="log">Logger for server events.</param>
    /// <param name="metrics">Optional metrics registry.</param>
    public GameServer(GameServerOptions opts, IDatagramSocket socket, IClock clock,
        IReadOnlyList<IGameModule> modules, Logger log, MetricsRegistry? metrics = null)
    {
        _opts = opts ?? throw new ArgumentNullException(nameof(opts));
        _log = log;
        ArgumentNullException.ThrowIfNull(socket);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(modules);
        if (opts.ViewRadiusChunks < 0 || opts.ViewRadiusChunks > 32)
            throw new ArgumentOutOfRangeException(nameof(opts), "ViewRadiusChunks must be in 0..32.");
        if (opts.MaxPlayers <= 0 || opts.TickRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(opts), "MaxPlayers and TickRate must be positive.");
        if (opts.MaxNameBytes is < 1 or > SessionMessages.MaxNameBytes)
            throw new ArgumentOutOfRangeException(nameof(opts), "MaxNameBytes must be in 1.." + SessionMessages.MaxNameBytes + ".");
        if (opts.IntentsPerTick is < 1 or > SessionMessages.MaxIntentsWaiting)
            throw new ArgumentOutOfRangeException(nameof(opts), "IntentsPerTick must be in 1.." + SessionMessages.MaxIntentsWaiting + ".");
        if (opts.LoginSeconds is < 1 or > 14) throw new ArgumentOutOfRangeException(nameof(opts), "LoginSeconds must be in 1..14.");
        int worldRate = opts.HostedWorld.Simulation.TickRate;
        if (opts.TickRate != worldRate)
        {
            throw new ArgumentException("The server would run " + opts.TickRate + " ticks per second, but its world simulates "
                + worldRate + ". Leave GameServerOptions.TickRate unset, or set HostedWorldOptions.Simulation to the same rate.",
                nameof(opts));
        }

        var replication = new ReplicationOptions { NearestK = opts.NearestK, InterestRadius = opts.InterestRadius };
        replication.Validate();
        SessionMessages.Validate(opts.NetConfig);
        var codecs = new ComponentCodecRegistry();
        _codecs = codecs;
        _ctx = new GameServerContext(codecs) { MaxMessageBytes = Math.Max(0, opts.NetConfig.MaxMessageSize - 2) };

        // The world exists before modules register so that Register can read ctx.Voxels, ctx.Collision, etc.
        // Its identity check is deferred until the codecs are frozen below.
        _world = new HostedWorld(opts.HostedWorld with
        {
            Codecs = codecs,
            RegionOf = opts.HostedWorld.RegionOf ?? RegionOfPosition,

            // A chunk that is not in memory streams as generated terrain, so all that a client sees must be loaded.
            Residency = opts.HostedWorld.Residency
                ?? HostedWorldOptions.ResidencyFor((opts.ViewRadiusChunks + GameServerOptions.ViewMarginChunks + 1) * WorldLayout.ChunkSize),
        });
        try
        {
            if (_world.Voxels.Materials.HasMissing)
            {
                // Clients number materials by the registry of the game and could not read a placeholder.
                throw new InvalidOperationException("The world holds content that the server no longer registers: "
                    + string.Join(", ", _world.Voxels.Materials.MissingKeys()) + ". Register these keys again; what they look like does not matter.");
            }

            _ctx.Attach(_world, opts.HostedWorld.Materials);
            foreach (var module in modules) module.Register(_ctx);
            codecs.Freeze();
            _world.CompleteIdentity();
            _ctx.Start();
        }
        catch
        {
            _world.Dispose();
            throw;
        }
        _contentHash = SessionMessages.ContentHash(opts.ContentHash, opts.HostedWorld.Materials, opts.HostedWorld.Layout);

        // A snapshot goes out as one unreliable message, and the transport refuses one that does not fit a datagram.
        _byteBudget = Math.Clamp(opts.EntityBudgetBytes, 256, opts.NetConfig.Mtu - PacketOverheadBytes);
        _replicator = new EntityReplicator(codecs, _world.Entities, e => _ctx.PositionOf(e), replication);

        var handshake = new ServerHandshake(opts.NetConfig, opts.Crypto, opts.IdentityKey, (addr, payload) => NetReason.None);
        _net = new NetServer(opts.NetConfig, socket, handshake, clock, metrics);
        _admitter = new PlayerAdmitter(_world.Entities, _ctx, opts.BanList, opts.MaxPlayers, () => _tick, _world, _codecs, _log)
        {
            MaxNameBytes = opts.MaxNameBytes,
            Net = _net,
            Dismiss = Dismiss,
            LoginTicks = (ulong)opts.LoginSeconds * (ulong)opts.TickRate,
        };
        _world.Capturing += _admitter.StageOnline;
        _ctx.Link = this;

        if (opts.LanDiscovery)
        {
            _discovery = new LanDiscoveryResponder(socket, clock, opts.NetConfig.ProtocolId, opts.NetConfig.ProtocolVersion, opts.GamePort);
            if (TryDecodeFingerprint(opts.Fingerprint, out byte[] fingerprint))
            {
                _discovery.SetFingerprint(fingerprint);
            }
            _net.Discovery = _discovery;
        }
    }

    /// <summary>Region of an entity by <see cref="GameServerContext.PositionOf"/>, for games that set no RegionOf.</summary>
    private RegionPos RegionOfPosition(EntityWorld entities, Entity entity)
    {
        Double3 p = _ctx.PositionOf(entity);
        return p.IsFinite ? WorldLayout.RegionOfCell(MathX.FloorToInt(p.X), MathX.FloorToInt(p.Z)) : default;
    }

    /// <summary>Number of admitted players.</summary>
    public int PlayerCount => _admitter.Count;

    /// <summary>True when the world stood in the last step, see <see cref="GameServerContext.PauseWorld"/>.</summary>
    public bool IsPaused { get; private set; }

    /// <inheritdoc cref="GameServerContext.Post"/>
    public bool Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_disposed) return false;
        _posted.Enqueue(action);
        return true;
    }

    /// <inheritdoc cref="GameServerContext.RequestSave"/>
    public void RequestSave() => _saveAsked = true;

    /// <summary>Module registration context (internal, used by tests).</summary>
    internal GameServerContext Context => _ctx;

    /// <summary>Current server tick.</summary>
    public ulong Tick => _tick;

    /// <summary>Intents dropped because they were malformed (wire format error).</summary>
    public long Malformed { get; private set; }

    /// <summary>Intents dropped for being empty, unknown, or from a player without an entity.</summary>
    public long Dropped { get; private set; }
    /// <summary>Count of connections dropped because an event or intent threw.</summary>
    public long ProtocolErrors { get; private set; }

    /// <summary>
    /// What the last save, automatic or not, could not write; null when everything is on disk as of that save. The changes
    /// stay in memory, the server goes on, and every later save tries them again. For a host to show to its operator; it may
    /// contain file paths.
    /// </summary>
    public string? SaveError { get; private set; }

    /// <summary>Regions with changes that are not on disk. They grow between two saves; see <see cref="SaveError"/> for a problem.</summary>
    public int UnsavedRegionCount => _world.UnsavedRegionCount;

    /// <summary>Runs the fixed-rate loop until cancelled. Ends with <see cref="Shutdown"/>.</summary>
    /// <param name="ct">Cancellation token.</param>
    public void Run(CancellationToken ct)
    {
        double tickSeconds = 1.0 / _opts.TickRate;
        long tickTicks = (long)(Stopwatch.Frequency * tickSeconds);
        long summaryEvery = Math.Max(1, _opts.TickRate * 60);
        long next = Stopwatch.GetTimestamp();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                Step();
                if (_tick % (ulong)summaryEvery == 0) LogSummary();
                next += tickTicks;
                long now = Stopwatch.GetTimestamp();
                long remaining = next - now;
                if (remaining > 0)
                {
                    Thread.Sleep((int)Math.Max(1, remaining * 1000 / Stopwatch.Frequency));
                }
                else
                {
                    next = now;
                }
            }
        }
        finally
        {
            Shutdown();
        }
    }

    /// <summary>
    /// Saves every player and the world and sets <see cref="SaveError"/>. A failure of one does not stop the others.
    /// The first failure and the recovery are logged, not the attempts between them.
    /// </summary>
    /// <param name="error">Says what was not saved; null when everything was.</param>
    private bool TrySave(out WorldSaveException? error)
    {
        Exception? cause = null;
        try
        {
            _world.SaveAll();
        }
        catch (Exception ex)
        {
            cause = ex; // also an error in the game's code: a server must save the rest and go on
        }

        _saveBegun = false;
        _autosaving = false;
        return SettleSave(cause, out error);
    }

    /// <summary>Starts a save of the players and the world beside the ticks. A later step takes note of its outcome.</summary>
    private void BeginAutosave()
    {
        _saveBegun = true;
        _autosaving = true;
        try
        {
            _world.BeginSave();
        }
        catch (Exception ex)
        {
            _saveBegun = false;
            _autosaving = false;
            SettleSave(ex, out _);
        }
    }

    /// <summary>Takes note of the outcome of a save that has ended.</summary>
    /// <param name="cause">What the save threw, if anything.</param>
    /// <param name="error">Says what was not saved; null when everything was.</param>
    private bool SettleSave(Exception? cause, out WorldSaveException? error)
    {
        bool saved = _admitter.Settle(out IReadOnlyList<string> players); // logs each player once
        cause ??= _world.SaveError;
        string? problem = cause?.Message ?? (_world.SaveProblem is { } held ? held + "." : null);
        int unsaved = _world.UnsavedRegionCount; // after a save beside the ticks also with changes made meanwhile
        string? world = problem is null ? null
            : "World changes that could not be written (" + unsaved + (unsaved == 1 ? " region): " : " regions): ") + problem;
        if (world is not null && !_worldSaveFails)
        {
            _log.Error(world + " They stay in memory and every save tries them again.");
        }
        else if (world is null && _worldSaveFails)
        {
            _log.Info("the world is saved again");
        }
        _worldSaveFails = world is not null;

        error = null;
        if (!saved || world is not null)
        {
            var text = new StringBuilder();
            foreach (string player in players)
            {
                PlayerNames.AppendQuoted(text.Append(text.Length == 0 ? "Player records that could not be written: " : ", "), player);
            }

            if (!saved) text.Append(". ");
            error = new WorldSaveException(text.Append(world).ToString().TrimEnd(), players, world is not null, unsaved, cause);
        }
        SaveError = error?.Message;
        return error is null;
    }

    /// <summary>Disconnects all clients, saves the world and releases owned resources. Idempotent.</summary>
    /// <exception cref="WorldSaveException">Something could not be saved and is lost; the message says what.</exception>
    public void Shutdown()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var link in _links.Values)
        {
            _net.Disconnect(link.Session.Connection, NetReason.Shutdown);
        }
        _links.Clear();
        _byPlayer.Clear();
        try
        {
            if (!TrySave(out WorldSaveException? error))
            {
                _log.Error("lost at shutdown: " + error!.Message);
                throw error;
            }
        }
        finally
        {
            _world.Capturing -= _admitter.StageOnline;
            _world.Dispose();
            _writer.Dispose();
            _message.Dispose();
            _discovery?.Dispose();
            _log.Info("server stopped at tick " + _tick);
        }
    }

    /// <inheritdoc />
    public void Dispose() => Shutdown();

    private void LogSummary()
    {
        _log.Info("tick " + _tick + " players " + _admitter.Count + " malformed " + Malformed + " dropped " + Dropped);
    }

    /// <summary>Decodes the hex identity fingerprint (32 bytes) advertised by LAN discovery; false if malformed.</summary>
    private static bool TryDecodeFingerprint(string hex, out byte[] fingerprint)
    {
        fingerprint = Array.Empty<byte>();
        if (hex.Length != 64)
        {
            return false;
        }

        try
        {
            fingerprint = Convert.FromHexString(hex);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Jobs;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Lighting;
using RedStrata.Net;
using RedStrata.Net.Handshake;
using RedStrata.Net.Security;
using RedStrata.Physics;
using RedStrata.Replication;
using RedStrata.Replication.Chunks;
using RedStrata.Replication.Session;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Client;

/// <summary>
/// The world of a game server, as a client sees it: streamed chunks, mirrored entities and the way to send input. Create it with
/// <see cref="Connect"/> and call <see cref="Update"/> once per frame. <see cref="PredictedBody{TState, TInput}"/> moves the own player.
/// </summary>
/// <remarks>
/// Everything belongs to the thread that calls <see cref="Update"/>, and every event comes from there. The server is not trusted:
/// what it can make the client keep is bounded, and a message that breaks the rules ends the connection.
/// </remarks>
public sealed class RemoteWorld : IDisposable
{
    /// <summary>Highest tick rate a server may name.</summary>
    public const int MaxTickRate = 240;

    /// <summary>Farthest coordinate accepted, in metres. Beyond it a step is too small for the precision of a double.</summary>
    internal const double MaxCoordinate = 1e8;

    /// <summary>Longest ray in metres.</summary>
    private const double MaxRayDistance = 4096;

    /// <summary>Cells the light solver visits per update while no view does it.</summary>
    private const int LightVisitsPerUpdate = 20_000;

    /// <summary>The server must let the player in, or refuse, within this time. The transport itself has shorter limits.</summary>
    private const double JoinSeconds = 15;

    /// <summary>Numbers that are left out at once at most. A longer pause ends the connection anyway.</summary>
    private const int MaxSkip = InputQueue.MaxAhead / 4;

    /// <summary>Chunks beyond the view radius that the terrain cache holds.</summary>
    private const int TerrainMargin = 3;

    private readonly RemoteWorldOptions _options;
    private readonly Logger _log;
    private readonly IDatagramSocket _socket;
    private readonly IClock? _clock;
    private readonly long _started = Stopwatch.GetTimestamp();
    private readonly NetClient _net;
    private readonly ClientSession _session;
    private readonly EntityMirror _mirror;
    private readonly QueryView _replicated;
    private readonly byte[] _intent = new byte[SessionMessages.MaxIntentBytes + 1];
    private readonly List<ChunkPos> _changed = new();

    /// <summary>Messages of this update. The transport bounds what one update can bring.</summary>
    private readonly Queue<(byte Type, byte[] Body)> _messages = new();
    private World? _world;
    private IPredicted? _predicted;
    private readonly double _connectedAt;
    private double _time;
    private double _dueSteps;
    private double _lastInputTime;
    private bool _newSnapshot;
    private bool _ackDue;
    private bool _disposed;

    private RemoteWorld(RemoteWorldOptions options)
    {
        _options = options;
        _log = options.Logger ?? Logger.None;
        _mirror = new EntityMirror(options.Codecs, Entities) { MaxEntities = options.MaxEntities };
        _replicated = Entities.Query().With<NetId>().Build();
        _clock = options.Clock;
        ICryptoProvider crypto = BclCryptoProvider.Instance;
        var handshake = new ClientHandshake(options.NetConfig, crypto, options.Server, options.Trust, ReadOnlyMemory<byte>.Empty);
        ulong content = SessionMessages.ContentHash(options.ContentHash, options.Materials, options.Layout);
        var hello = new HelloMessage(options.NetConfig.ProtocolVersion, content, options.Codecs.SchemaHash, options.PlayerName);
        SessionMessages.EncodeHello(in hello); // refuses a name that is too long now and not when the server answers
        _socket = options.Socket ?? new UdpDatagramSocket(new IPEndPoint(LocalAddressFor(options.Server), 0), backgroundReceive: true);
        _net = new NetClient(options.NetConfig, _socket, handshake, options.Server, new SecondsClock(this));
        _session = new ClientSession(_net, Enter, hello, new Port(this))
        {
            Login = options.Login,
            MessageReceived = (type, body) => _messages.Enqueue((type, body.ToArray())),
        };
        _time = _connectedAt = ReadClock();
        _net.Connect();
    }

    /// <summary>Starts to connect and returns at once. Freezes the materials. Problems with the server show in <see cref="State"/>.</summary>
    /// <exception cref="ArgumentException">An option is wrong.</exception>
    public static RemoteWorld Connect(RemoteWorldOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        options.Materials.Freeze(); // the server compares them with its own only once
        return new RemoteWorld(options);
    }

    /// <summary>What the connection does.</summary>
    public RemoteState State { get; private set; }

    /// <summary>Why the connection ended, in English, for a log; null while it lasts. For words of its own a game has <see cref="CloseCode"/>.</summary>
    public string? CloseReason { get; private set; }

    /// <summary>
    /// The kind of <see cref="CloseReason"/>, <see cref="NetReason.None"/> while the connection lasts. <see cref="NetReason.Graceful"/>: one of the
    /// two left. <see cref="NetReason.Timeout"/> and <see cref="NetReason.HandshakeTimeout"/>: no answer. <see cref="NetReason.AuthFailed"/>: the
    /// server has another key than the one that the player trusts. <see cref="NetReason.ProtocolError"/>: invalid data.
    /// <see cref="NetReason.Rejected"/>: the server refused the player. <see cref="NetReason.Kicked"/>: it removed a player who was in the game.
    /// <see cref="Rejected"/> says why when the server told so.
    /// </summary>
    public NetReason CloseCode { get; private set; }

    /// <summary>Why the server refused or removed the player; null when it did not, or did not say.</summary>
    public SessionRejectReason? Rejected => _session.RejectReason;

    /// <summary>Ticks per second of the server. The own player makes as many steps.</summary>
    public int TickRate => Need().TickRate;

    /// <summary>The streamed cells. Changes that the client makes itself are lost when the server sends the chunk again.</summary>
    /// <exception cref="InvalidOperationException">Still <see cref="RemoteState.Connecting"/>, as for all parts of the world.</exception>
    public VoxelWorld Voxels => Need().Voxels;

    /// <summary>Terrain and light around the focus.</summary>
    public ColumnStreamer Columns => Need().Columns;

    /// <summary>Worker threads owned by this world and shared with the view.</summary>
    public JobScheduler Jobs => Need().Jobs;

    /// <summary>The streamed land and <see cref="Solids"/>. Chunks that did not arrive are walls.</summary>
    public ICollisionSource Collision => Need().Collision;

    /// <summary>Solid objects for <see cref="Collision"/> that are not cells, for example of mirrored buildings. The game fills it.</summary>
    public SolidSet Solids { get; } = new();

    /// <summary>The mirrored entities. Every snapshot writes them again, so the game only reads them.</summary>
    public EntityWorld Entities { get; } = new();

    /// <summary>Server tick of the newest snapshot, 0 before the first. It rises by one per tick, from when the player joined.</summary>
    public long SnapshotTick => _mirror.LastApplied;

    /// <summary>Time for a message to the server and its answer, in milliseconds.</summary>
    public int RoundTripMs => (int)_net.Stats.RttMs;

    /// <summary>A chunk arrived, changed or left. <see cref="Columns"/> knows already.</summary>
    public event Action<ChunkPos>? ChunkChanged;

    /// <summary>
    /// The entities are those of a new snapshot. It comes before the steps of the own player are made again, so <see cref="Solids"/>
    /// that the handler brings up to date count for them.
    /// </summary>
    public event Action? SnapshotArrived;

    /// <summary>
    /// A message of the game arrived, sent with <c>GameServerContext.Send</c>. Each comes once and in the order of the server, but a snapshot or a
    /// chunk that the server sent before it may still be on its way. Add the handler right after <see cref="Connect"/>: a message that nobody takes is
    /// dropped. A handler that throws <see cref="WireFormatException"/> ends the connection, as other invalid data does.
    /// </summary>
    public event SessionMessageHandler? MessageArrived;

    /// <summary>The own player, once the first snapshot holds it.</summary>
    public bool TryGetSelf(out Entity entity)
    {
        entity = default;
        return _session.Welcome.NetId != 0 && _mirror.TryGetEntity(_session.Welcome.NetId, out entity);
    }

    /// <summary>True when the server sent the chunk.</summary>
    public bool HasChunk(ChunkPos chunk) => _world is { } w && w.Chunks.Holds(chunk);

    /// <summary>
    /// The pose of an entity between the snapshots, <see cref="RemoteWorldOptions.InterpolationSeconds"/> behind the newest one.
    /// For all but the own player.
    /// </summary>
    public bool TryGetPose(Entity entity, out Pose pose)
    {
        pose = default;
        return _world is { } w && Entities.TryGet(entity, out NetId id) && w.Poses.TryGet(id.Value, out pose);
    }

    /// <summary>
    /// First solid land along a ray. The distance is limited to 4096 m. Land in a chunk that did not arrive is a miss, and so is an
    /// argument that is not a number.
    /// </summary>
    public RaycastHit Raycast(Double3 origin, Double3 direction, double maxDistance)
    {
        VoxelWorld voxels = Need().Voxels;
        if (!IsValid(origin) || !(maxDistance >= 0)) return RaycastHit.Miss;
        RaycastHit hit = voxels.Raycast(origin, direction, Math.Min(maxDistance, MaxRayDistance), MaterialFlags.Solid);
        return hit.Hit && HasChunk(WorldLayout.ChunkOf(hit.Cell)) ? hit : RaycastHit.Miss;
    }

    /// <summary>
    /// First thing along a ray, land or an object of <see cref="Solids"/>; the object when both are at the same distance. The limits
    /// of <see cref="Raycast"/> apply. An object that holds the origin is not hit.
    /// </summary>
    /// <param name="origin">Start of the ray.</param>
    /// <param name="direction">Direction of any length.</param>
    /// <param name="maxDistance">Longest distance in metres.</param>
    /// <param name="land">The land when it was hit, else a miss.</param>
    /// <param name="solid">The object when one was hit, else the default value.</param>
    /// <returns>True when either was hit.</returns>
    public bool Pick(Double3 origin, Double3 direction, double maxDistance, out RaycastHit land, out SolidHit solid)
    {
        land = Raycast(origin, direction, maxDistance);
        solid = default;
        if (!IsValid(origin) || !(maxDistance >= 0)) return false;
        double reach = land.Hit ? land.Distance : Math.Min(maxDistance, MaxRayDistance);
        if (Solids.TryRaycast(origin, direction, reach, out solid)) land = RaycastHit.Miss;
        return land.Hit || solid.Id != 0;
    }

    /// <summary>Receives and applies what the server sent. Call once per frame.</summary>
    /// <param name="focus">Center for terrain and light, usually the camera. Null: the own player.</param>
    public void Update(Double3? focus = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        double now = ReadClock();
        double seconds = Math.Max(0, now - _time);
        _time = now;
        if (State == RemoteState.Closed) return;

        if (_world is { } w)
        {
            w.Poses.Advance(seconds);
            w.Pace.Advance(seconds);
            _dueSteps += seconds * w.TickRate * w.Pace.Pace;
        }

        Receive();
        if (State == RemoteState.Connecting && _time - _connectedAt > JoinSeconds)
            Close("The server did not answer the player.", NetReason.Timeout);
        if (State == RemoteState.Closed || _world is not { } world) return;

        DeliverMessages();
        if (State == RemoteState.Closed) return;

        _predicted?.Advance(seconds);
        if (_newSnapshot)
        {
            _newSnapshot = false;
            SnapshotArrived?.Invoke();
            if (State == RemoteState.Closed) return;
            _predicted?.Reconcile();
            if (State == RemoteState.Closed) return;
        }

        foreach (ChunkPos chunk in _changed) world.Columns.InvalidateColumn(chunk.X, chunk.Z);
        for (int i = 0; i < _changed.Count && State != RemoteState.Closed; i++) ChunkChanged?.Invoke(_changed[i]);
        _changed.Clear();
        if (State == RemoteState.Closed) return; // a handler left the world

        Double3? self = TryGetSelf(out Entity own) ? _options.PoseOf(Entities, own)?.Position : null;
        if (State == RemoteState.Closed) return;
        if (State == RemoteState.Loading && self is { } at && ArrivedAround(world, at))
        {
            State = RemoteState.Playing;
            _dueSteps = 0;
        }

        if ((focus ?? self) is { } center) world.Columns.SetFocus([center]);
        world.Columns.PumpVisits(LightVisitsPerUpdate);
    }

    /// <summary>
    /// Steps that the own player has to make now, usually 0 or 1. Call it once after each <see cref="Update"/> and make as many. The
    /// time comes from the clock, and it runs up to 2 % faster or slower than the real one, so that the inputs reach the server
    /// just in time. After a short hitch the missed steps are made up; after a longer one they are left out, as on the server.
    /// </summary>
    public int StepsDue()
    {
        if (State != RemoteState.Playing) return 0;
        int steps = (int)Math.Min(_dueSteps, int.MaxValue);
        if (steps > Need().RepeatLimit)
        {
            // The server repeated the last input for a while and then stopped. The numbers of that time are used up or not needed.
            _dueSteps = 0;
            LeaveOut(steps - 1);
            return 1;
        }

        _dueSteps -= steps;
        return steps;
    }

    /// <summary>
    /// Sends the input of one step, 1 to 64 bytes, and returns its number; 0 when it was not sent. For games that do not use
    /// <see cref="PredictedBody{TState, TInput}"/>, which calls this. The server takes it in <c>GameServerContext.OnInput</c>.
    /// </summary>
    public ulong SendInput(ReadOnlySpan<byte> input)
    {
        if (State != RemoteState.Playing) return 0;
        World world = Need();

        // For a game with a timer of its own, which does not call StepsDue. Longer than any hitch that StepsDue makes up.
        if (_time - _lastInputTime > (2.0 * world.RepeatLimit) / world.TickRate) LeaveOut(world.RepeatLimit + 1);
        _lastInputTime = _time;
        ulong number = _session.SendInput(input);
        _net.Update(); // sends it now and not with the next frame
        return number;
    }

    private void LeaveOut(int inputs)
    {
        _lastInputTime = _time;
        if (_session.LastInputSent > 0) _session.SkipInputs(Math.Min(inputs, MaxSkip));
    }

    /// <summary>
    /// Sends an intent: something that happens once, such as a click or a chat line. The server takes it in
    /// <c>GameServerContext.OnIntent</c>, up to 16 per tick. What was sent arrives, and in order, unless the connection ends.
    /// </summary>
    /// <returns>
    /// False when nothing was sent: it is too long, the connection is not there, or too many are on the way or wait at the server,
    /// about 250 small ones. In the last case try again after the next <see cref="Update"/>.
    /// </returns>
    public bool Send(byte type, ReadOnlySpan<byte> body)
    {
        if (State is RemoteState.Connecting or RemoteState.Closed || body.Length >= SessionMessages.MaxIntentBytes) return false;
        _intent[0] = type;
        body.CopyTo(_intent.AsSpan(1));
        return _session.SendIntent(_intent.AsSpan(0, body.Length + 1));
    }

    /// <summary>Leaves the server and frees the workers and the world. A view of <see cref="Columns"/> must be disposed before.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        if (State != RemoteState.Closed) Close("The client left.", NetReason.Graceful);
        _disposed = true;
        _world?.Dispose();
        if (_options.Socket is null) _socket.Dispose();
    }

    internal ulong LastInputSent => _session.LastInputSent;

    internal ulong LastInputUsed => _mirror.LastInput;

    internal InputPace Pace => Need().Pace;

    internal double StepFraction => Math.Clamp(_dueSteps, 0, 1);

    internal double SecondsPerTick => 1.0 / Need().TickRate;

    /// <summary>The inputs belong to one body, because there is one for each tick.</summary>
    internal void SetPredicted(IPredicted body)
    {
        if (_predicted is not null) throw new InvalidOperationException("This world has a predicted body already.");
        _predicted = body;
    }

    /// <summary>Ends the connection because the server broke the rules.</summary>
    internal void Fail(string what)
    {
        if (State == RemoteState.Closed) return;
        _log.Warn("Left the server " + _options.Server + ": " + what);
        Close("The server sent invalid data: " + what, NetReason.ProtocolError);
    }

    internal static bool IsValid(Double3 p) =>
        Math.Abs(p.X) <= MaxCoordinate && Math.Abs(p.Y) <= MaxCoordinate && Math.Abs(p.Z) <= MaxCoordinate; // false for NaN

    private void Receive()
    {
        try
        {
            _session.Update();
        }
        catch (WireFormatException ex)
        {
            Fail(ex.Message);
            return;
        }
        catch
        {
            Close("The client could not make the login or the world.", NetReason.Graceful); // the game's code threw
            throw;
        }

        if (_session.RejectReason is { } rejected)
        {
            DeliverMessages(); // the server may have sent a word about it
            if (_world is null) Close("The server refused the player: " + rejected + ".", NetReason.Rejected);
            else Close("The server removed the player: " + rejected + ".", NetReason.Kicked);
        }
        else if ((_session.Fault ?? _world?.Chunks.Fault) is { } fault)
        {
            Fail(fault);
        }
        else if (_net.State == NetClientState.Disconnected)
        {
            DeliverMessages();
            Close("The connection ended: " + _net.Reason + ".", _net.Reason);
        }
    }

    /// <summary>Hands out what arrived. A handler may leave the world.</summary>
    private void DeliverMessages()
    {
        while (State != RemoteState.Closed && _messages.TryDequeue(out (byte Type, byte[] Body) message))
        {
            try
            {
                MessageArrived?.Invoke(message.Type, message.Body);
            }
            catch (WireFormatException ex)
            {
                Fail("message " + message.Type + ": " + ex.Message);
            }
        }
    }

    private void Close(string why, NetReason reason)
    {
        if (State == RemoteState.Closed) return;
        State = RemoteState.Closed;
        CloseReason = why;
        CloseCode = reason;
        _net.Disconnect(reason is NetReason.Rejected or NetReason.Kicked ? NetReason.Graceful : reason);
        _changed.Clear();
        _messages.Clear();
    }

    /// <summary>Makes the world for the parameters of the server.</summary>
    private ChunkReceiver Enter(WelcomeMessage welcome)
    {
        if (welcome.TickRate is < 1 or > MaxTickRate) throw new WireFormatException("Tick rate " + welcome.TickRate + ".");
        _world = new World(_options, Solids, welcome);
        _world.Chunks.Changed += _changed.Add;
        State = RemoteState.Loading;
        return _world.Chunks;
    }

    private void OnSnapshot(ReadOnlySpan<byte> packet)
    {
        if (State == RemoteState.Closed || _world is not { } world) return;
        try
        {
            if (_mirror.Apply(packet) != ReplicationApplyResult.Applied) return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) // also what a codec of the game throws at bad values
        {
            Fail("snapshot: " + ex.Message);
            return;
        }

        if (!_session.ConfirmIntents(_mirror.IntentsTaken))
        {
            Fail("an intent was confirmed that was never sent");
            return;
        }

        ulong sent = _session.LastInputSent;
        if (_mirror.LastInput > sent + (ulong)world.RepeatLimit)
        {
            Fail("an input was confirmed that was never sent");
            return;
        }

        _ackDue = true;
        _newSnapshot = true;
        int skip = world.Pace.Observe(_mirror.LastInput, _mirror.InputsWaiting, sent);
        if (sent > 0) _session.SkipInputs(skip);

        long tick = _mirror.LastApplied;
        world.Poses.Arrived(tick);
        foreach (var row in _replicated.Each<NetId>())
        {
            if (_options.PoseOf(Entities, row.Entity) is not { } pose) continue;
            if (!IsValid(pose.Position) || !double.IsFinite(pose.Yaw))
            {
                Fail("an entity is outside the world");
                return;
            }

            world.Poses.Add(row.C1.Value, tick, in pose);
        }

        world.Poses.DropOthers(tick);
    }

    private static bool ArrivedAround(World world, Double3 position)
    {
        ChunkPos center = WorldLayout.ChunkOf(position.FloorToCell());
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                if (!world.Chunks.Holds(new ChunkPos(center.X + dx, center.Z + dz))) return false;
            }
        }

        return true;
    }

    private World Need() => _world ?? throw new InvalidOperationException("The server has not answered yet, so there is no world.");

    private double ReadClock() => _clock is null ? Stopwatch.GetElapsedTime(_started).TotalSeconds : _clock.NowMs / 1000.0;

    /// <summary>A server on this machine is reached without opening a port to the network.</summary>
    private static IPAddress LocalAddressFor(NetAddress server)
    {
        IPAddress address = server.EndPoint?.Address ?? throw new ArgumentException("The address of the server is not an IP address.", nameof(server));
        bool v6 = address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6;
        if (IPAddress.IsLoopback(address)) return v6 ? IPAddress.IPv6Loopback : IPAddress.Loopback;
        return v6 ? IPAddress.IPv6Any : IPAddress.Any;
    }

    /// <summary>The transport counts in whole milliseconds, movement needs finer ones. Both read the same timer.</summary>
    private sealed class SecondsClock(RemoteWorld world) : IClock
    {
        public long NowMs => world._clock?.NowMs ?? (long)Stopwatch.GetElapsedTime(world._started).TotalMilliseconds;
    }

    private sealed class Port(RemoteWorld world) : ISessionEntityPort
    {
        public void OnAck(ulong snapshotId, uint earlier)
        {
        }

        public void OnEntityPayload(ReadOnlySpan<byte> payload) => world.OnSnapshot(payload);

        public bool TryGetAck(out ulong snapshotId, out uint earlier)
        {
            snapshotId = (ulong)world._mirror.LastApplied;
            earlier = world._mirror.AppliedBefore;
            bool due = world._ackDue;
            world._ackDue = false;
            return due;
        }
    }

    /// <summary>What exists only after the welcome.</summary>
    private sealed class World : IDisposable
    {
        public World(RemoteWorldOptions options, SolidSet solids, in WelcomeMessage welcome)
        {
            TickRate = (int)welcome.TickRate;
            RepeatLimit = InputQueue.RepeatLimitFor(TickRate);
            Voxels = new VoxelWorld(options.Layout, options.Materials, options.Field(welcome.Seed));
            Chunks = ChunkReceiver.WithLimit(Voxels, options.MaxChunks);
            Collision = new RemoteCollision(Voxels, Chunks, solids);
            Poses = new PoseHistory(TickRate, options.InterpolationSeconds);
            Pace = new InputPace(TickRate);
            Jobs = new JobScheduler(options.WorkerThreads == 0 ? JobScheduler.DefaultWorkerCount : options.WorkerThreads, "rs-remote");
            try
            {
                int side = (2 * (options.ViewRadius + TerrainMargin)) + 1;
                Voxels.EnableTerrainCache(Jobs, side * side * 5 / 4);
                Columns = new ColumnStreamer(Voxels, Jobs, (cx, cz) => Chunks.Holds(new ChunkPos(cx, cz)), options.ViewRadius, options.Logger);
                if (options.Light is not null) Columns.EnableLight(options.Light);
            }
            catch
            {
                Voxels.Terrain?.Dispose();
                Jobs.Dispose();
                throw;
            }
        }

        public int TickRate { get; }

        public int RepeatLimit { get; }

        public VoxelWorld Voxels { get; }

        public ChunkReceiver Chunks { get; }

        public PoseHistory Poses { get; }

        public InputPace Pace { get; }

        public JobScheduler Jobs { get; }

        public ColumnStreamer Columns { get; }

        public ICollisionSource Collision { get; }

        public void Dispose()
        {
            Columns.Dispose();
            Voxels.Terrain?.Dispose();
            Jobs.Dispose();
        }
    }
}

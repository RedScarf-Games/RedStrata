using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Hosting;
using RedStrata.Physics;
using RedStrata.Physics.Bodies;
using RedStrata.Replication.Session;
using RedStrata.Simulation;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Server;

/// <summary>What a module reaches of the running server.</summary>
internal interface IServerLink
{
    int PlayerCount { get; }

    bool TrySend(Entity player, byte type, ReadOnlySpan<byte> body);

    bool Kick(Entity player, SessionRejectReason reason);

    bool Post(Action action);

    void RequestSave();
}

/// <summary>Handles one raw intent. <paramref name="payload"/> excludes the leading type byte.</summary>
public delegate void IntentHandler(Entity player, ReadOnlySpan<byte> payload);

/// <summary>
/// Handles the input of a player for one tick, 1 to 64 bytes. <paramref name="input"/> is empty while the player gives none, and then
/// must stand still. When an input did not arrive in time, the last one comes again, so it holds what the player keeps pressed
/// and not a single event such as a click.
/// </summary>
public delegate void InputHandler(Entity player, ReadOnlySpan<byte> input);

/// <summary>
/// Registration surface given to <see cref="IGameModule"/>. The hosted world services (entities, voxels, collision,
/// fluids, physics, materials, transactions, events) are available during Register. Systems added during Register
/// run once the server starts. The component codecs are not frozen until every module has registered, so do not
/// read <see cref="ComponentCodecRegistry.SchemaHash"/> during Register.
/// </summary>
public sealed class GameServerContext
{
    private readonly Dictionary<byte, IntentHandler> _intents = new();
    private readonly List<ISystem> _systems = new();
    private readonly List<QueryView> _replicated = new();
    private readonly List<Entity> _unsent = new();
    private HostedWorld? _world;
    private MaterialRegistry? _materials;
    private bool _started;

    internal GameServerContext(ComponentCodecRegistry codecs)
    {
        Codecs = codecs;
    }

    /// <summary>Component codec registry. Not frozen while modules register.</summary>
    public ComponentCodecRegistry Codecs { get; }

    /// <summary>
    /// The hosted world. The server owns, ticks and saves it: use it to attach a game facade or to reach the simulation,
    /// never to call Tick, SaveAll or Dispose. During Register do not load regions; the world identity is not verified yet.
    /// </summary>
    public HostedWorld World => Hosted;

    /// <summary>Entity world of the hosted world.</summary>
    public EntityWorld Entities => Hosted.Entities;

    /// <summary>Voxel world of the hosted world.</summary>
    public VoxelWorld Voxels => Hosted.Voxels;

    /// <summary>Rigid-body physics world.</summary>
    public PhysicsWorld Physics => Hosted.Physics;

    /// <summary>Loads and pins the region containing a cell; returns false if it is quarantined or unavailable.</summary>
    /// <param name="cell">Any cell inside the region to load.</param>
    /// <returns>True when the region is resident.</returns>
    public bool EnsureLoaded(Int3 cell) => Hosted.EnsureLoaded(cell);

    /// <summary>Collision queries over the voxel world.</summary>
    public ICollisionSource Collision => Hosted.Collision;

    /// <summary>Fluid level queries over the voxel world.</summary>
    public IFluidSource Fluids => Hosted.Fluids;

    /// <summary>Transaction coordinator committed each tick.</summary>
    public TransactionCoordinator Transactions => Hosted.Simulation.Transactions;

    /// <summary>Event bus published to during ticks.</summary>
    public EventBus Events => Hosted.Simulation.Events;

    /// <summary>Material registry of the hosted world.</summary>
    public MaterialRegistry Materials => _materials ?? throw NotAvailable();

    /// <summary>World position of an entity, used for replication and chunk focus. Defaults to the origin.</summary>
    public Func<Entity, Double3> PositionOf { get; set; } = static _ => Double3.Zero;

    /// <summary>
    /// Creates the player entity on admission. Required before any player can join. Do not give the entity a
    /// <see cref="PersistentId"/>: the server stores players as player records, and a region would store it once more.
    /// </summary>
    public Func<PlayerJoin, Entity>? SpawnPlayer { get; set; }

    /// <summary>
    /// Decides who may join and under which id the server stores them. It runs on the thread of the server, so it must not wait:
    /// look a key up and answer at once, or give the answer later with <see cref="JoinDecision.Wait"/>. The name and the ban list are checked before, the
    /// number of players after. When it throws, the connection is closed. Null: everybody may join, and the id is a hash of the name, so any name can be claimed.
    /// </summary>
    public Func<JoinRequest, JoinDecision>? AdmitPlayer { get; set; }

    /// <summary>
    /// Raised when a player has joined and <see cref="Send"/> reaches the client, after <see cref="SpawnPlayer"/> and the stored state. The place to
    /// send what a new client must know.
    /// </summary>
    public event Action<Entity>? PlayerJoined;

    /// <summary>
    /// Raised when a player has left, for each entity that <see cref="SpawnPlayer"/> made, also when the player could not join after
    /// all. The entity still exists, unless the game destroyed it before, and what the handler changes is saved with the player.
    /// The server destroys it afterwards; the handler must not. Not raised when the server shuts down.
    /// </summary>
    public event Action<Entity>? PlayerLeft;

    /// <summary>
    /// Sends a message to one player: something that happens once, such as a chat line, or data that is no component. The client gets it from
    /// <c>RemoteWorld.MessageArrived</c>. What was sent arrives, and in order, unless the connection ends. It shares the bandwidth of the connection with
    /// the land and the snapshots, so send large data in parts.
    /// </summary>
    /// <param name="player">Entity of the player.</param>
    /// <param name="type">Type for the game to tell messages apart.</param>
    /// <param name="body">At most <see cref="MaxMessageBytes"/>. It is copied.</param>
    /// <returns>
    /// False when nothing was sent: the player is not in the game, or about 250 messages or two of the largest size are on the way. Then try again in a
    /// later tick.
    /// </returns>
    /// <exception cref="ArgumentException">The body is too large.</exception>
    public bool Send(Entity player, byte type, ReadOnlySpan<byte> body)
    {
        if (body.Length > MaxMessageBytes) throw new ArgumentException("A message has at most " + MaxMessageBytes + " bytes.", nameof(body));
        return Link is { } link && link.TrySend(player, type, body);
    }

    /// <summary>
    /// Removes a player from the game and tells the client why. It happens in the next step of the server, or in this one when an intent or a login
    /// asks for it, so it is safe from anywhere on the thread of the server. The player is saved and <see cref="PlayerLeft"/> is raised as when the client
    /// leaves by itself. The client gets <c>RemoteWorld.CloseCode</c> <c>Kicked</c> and the reason in <c>RemoteWorld.Rejected</c>; for words, <see cref="Send"/>
    /// them before.
    /// </summary>
    /// <param name="player">Entity of the player.</param>
    /// <param name="reason">A game has reasons of its own from <see cref="SessionRejectReason.FirstOfGame"/> on.</param>
    /// <returns>False when the entity is no player in the game.</returns>
    public bool Kick(Entity player, SessionRejectReason reason = SessionRejectReason.Kicked) => Link is { } link && link.Kick(player, reason);

    /// <summary>Players in the game. 0 while modules register.</summary>
    public int PlayerCount => Link?.PlayerCount ?? 0;

    /// <summary>
    /// Asked in every step, after the intents: true lets the world stand, for example while nobody is there or while the only player has a menu open.
    /// Systems, fluids and bodies then make no tick, inputs are used up without <see cref="OnInput"/>, and edits wait. Connections, logins, intents, messages,
    /// snapshots, the loading of land and saves go on. Null: the world never stands.
    /// </summary>
    public Func<bool>? PauseWorld { get; set; }

    /// <summary>
    /// Runs an action on the thread of the server at the start of its next step, in the order of the calls. For any thread, for example that of a
    /// console. An exception is logged. Give the answer to the caller from the action. False when the server is not there, or no more: then it never runs. An action
    /// that still waits when the server shuts down does not run either.
    /// </summary>
    public bool Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return Link is { } link && link.Post(action);
    }

    /// <summary>
    /// Saves the players and the world beside the ticks, soon after this step and not only when <see cref="GameServerOptions.AutosaveSeconds"/> are over.
    /// For any thread. Many calls before it starts make one save. <see cref="GameServer.SaveError"/> tells the outcome; to wait for it, call
    /// <see cref="GameServer.SaveAll"/> in <see cref="GameServer.Post"/>.
    /// </summary>
    public void RequestSave() => Link?.RequestSave();

    /// <summary>Largest body of <see cref="Send"/>: <see cref="RedStrata.Net.NetConfig.MaxMessageSize"/> without the two bytes before it.</summary>
    public int MaxMessageBytes { get; internal init; }

    /// <summary>
    /// Sends an entity to the clients from now on, until it is destroyed: the components whose codec is
    /// <see cref="ComponentCodecFlags.Replicated"/>. Returns its <see cref="NetId"/>; a second call changes nothing. Players have one
    /// already. The id is not saved, so call this again for an entity that came with a region, or use <see cref="ReplicateAll{T}"/>.
    /// <see cref="PositionOf"/> must know where the entity is. One that does not change costs no bandwidth once a client has it.
    /// A packet has at most <see cref="GameServerOptions.EntityBudgetBytes"/> bytes (and what the MTU allows), 32 of them for the
    /// header. A new entity needs all its components in one packet; later, what does not fit one packet arrives in parts. A new
    /// entity that does not fit, a component that no packet holds and a component above 4096 bytes are not sent. A player entity
    /// whose changes do not fit one packet arrives in parts too: its client may never get all of it, and the number of the last
    /// input stops there. The server logs each such entity once and counts it in <see cref="GameServer.OversizedEntities"/>.
    /// </summary>
    public uint Replicate(Entity entity) => Entities.AssignNetId(entity);

    /// <summary>
    /// Sends every entity that has a <typeparamref name="T"/> to the clients, as <see cref="Replicate"/> does with one: those that exist, those
    /// that a system makes later and those that come with a region. It looks after each tick of the world and before the snapshot, so
    /// nothing is a tick late. An entity that loses its <typeparamref name="T"/> is still sent, without it, until it is destroyed; one that is frozen
    /// or disabled is not. Must be called during module registration; throws once the server has started.
    /// </summary>
    public void ReplicateAll<T>() where T : unmanaged
    {
        if (_started)
        {
            throw new InvalidOperationException("ReplicateAll must be called during module registration, before the server starts.");
        }

        _replicated.Add(Entities.Query().With<T>().Without<NetId>().Build());
    }

    /// <summary>Gives the new entities of <see cref="ReplicateAll{T}"/> their ids. Without new ones it only looks at empty queries.</summary>
    internal void ReplicateNew()
    {
        foreach (QueryView query in _replicated)
        {
            _unsent.Clear();
            foreach (ChunkView chunk in query.Chunks()) _unsent.AddRange(chunk.Entities);

            // An id moves an entity to other storage, so not while the query runs.
            foreach (Entity entity in _unsent) Replicate(entity);
        }
    }

    /// <summary>
    /// Registers a simulation system. Systems run once per simulation tick, in the scheduler's dependency order.
    /// Must be called during module registration; throws once the server has started.
    /// </summary>
    public void AddSystem(ISystem system)
    {
        ArgumentNullException.ThrowIfNull(system);
        if (_started)
        {
            throw new InvalidOperationException("Systems must be added during module registration, before the server starts.");
        }

        _systems.Add(system);
    }

    /// <summary>Registers a raw intent handler for a type byte. Throws on duplicate registration.</summary>
    public void OnIntent(byte type, IntentHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (_intents.ContainsKey(type))
        {
            throw new InvalidOperationException($"Intent type 0x{type:X2} is already registered.");
        }

        _intents[type] = handler;
    }

    /// <summary>
    /// Sets what takes the inputs of the players, <c>ClientSession.SendInput</c> on the client. It is called before the world ticks,
    /// exactly once per tick for each player in the world, so a client cannot move faster by sending more. The state that the tick
    /// leads to goes out with the number of the input, so the client can predict its own movement. There is one handler.
    /// </summary>
    public void OnInput(InputHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (Input is not null) throw new InvalidOperationException("An input handler is already registered.");
        Input = handler;
    }

    /// <summary>What sends, once the server has a network.</summary>
    internal IServerLink? Link { get; set; }

    internal void RaisePlayerJoined(Entity entity) => PlayerJoined?.Invoke(entity);

    internal void RaisePlayerLeft(Entity entity) => PlayerLeft?.Invoke(entity);

    /// <summary>The handler of <see cref="OnInput"/>, null when the game uses none.</summary>
    internal InputHandler? Input { get; private set; }

    private HostedWorld Hosted => _world ?? throw NotAvailable();

    private static InvalidOperationException NotAvailable() =>
        new("World services are not available during module registration.");

    /// <summary>Binds the hosted world. Called once by the server constructor.</summary>
    internal void Attach(HostedWorld world, MaterialRegistry materials)
    {
        _world = world;
        _materials = materials;
    }

    /// <summary>Adds the registered systems to the scheduler and closes registration.</summary>
    internal void Start()
    {
        foreach (ISystem system in _systems)
        {
            Hosted.Simulation.Scheduler.Add(system);
        }

        _systems.Clear();
        _started = true;
    }

    internal bool TryDispatch(Entity player, byte type, ReadOnlySpan<byte> payload)
    {
        if (!_intents.TryGetValue(type, out IntentHandler? handler))
        {
            return false;
        }

        handler(player, payload);
        return true;
    }
}

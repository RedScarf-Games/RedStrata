# 02 — Architecture

## Modules

The [module map](../README.md#module-map) says what each module does. Dependencies point down this list, without cycles:

| Layer | Modules (`RedStrata.*`) | References |
| --- | --- | --- |
| Screen | `App` | Assets, Core, Platform, Render.GL |
| | `View` | Core, Lighting, Meshing, Render.GL, World |
| Remote play | `Client` | Core, Entities, Lighting, Net, Physics, Replication, World |
| | `UI` | Core, Platform, Render.GL |
| | `Audio`, `Render.GL` | Core, Platform |
| | `Fonts` | Assets, Core, Platform |
| | `Meshing`, `Lighting` | Core, World |
| | `Platform.Win32`, `Platform.Mobile` | Core, Platform |
| Game facade | `Gameplay` | Hosting and the modules below it, Lighting |
| Hosts | `Server` | Hosting, Replication, Net, Mcp and the modules below them |
| | `Hosting` | Content, Core, Entities, Physics, Simulation, Storage, World |
| Runtime | `Replication` | Core, Entities, Net, World |
| | `Simulation` | Core, Entities, World |
| | `Content` | Core, World |
| Base | `World`, `Entities`, `Physics`, `Storage`, `Net`, `Assets`, `Mcp` | Core |
| | `Core`, `Platform` | nothing |

`Assets.Pipeline` references Assets, Core and Fonts. Only tools and content builds use it.

Rules:

- The engine never references a game.
- `Server` and everything below it never reference client modules, so a server runs headless.
- `App`, `View`, `Gameplay` and `Client` do not reference each other, and none references a platform assembly. The game passes a `GamePlatform` to `Run`.
- The Android projects in `android/` are outside `src/`. `RedStrata.Platform.Android` references Core, Fonts, Platform and Platform.Mobile.

## A game

Keep the rules in a project that references `RedStrata.Gameplay` but no client module. The client and the server both use it.

```
MyGame.Game/     components, systems, intents, generator
MyGame/          client: a GameApp subclass, screens
MyGame.Server/   dedicated server: an IGameModule
```

[09](09-game-api.md) describes the client API. A server game implements `IGameModule`, whose one method is `void Register(GameServerContext ctx)`.

| Mode | Host | Transport |
| --- | --- | --- |
| Local single-player | `GameWorld` in the client process | none |
| Dedicated server | `GameServer` (`rs-server`) | UDP |
| Embedded server, tests | `GameServer` in the same process | loopback |

A game joins a server with `RemoteWorld` of `RedStrata.Client`, which draws nothing ([09](09-game-api.md#playing-on-a-server)).

## Threads

| Thread | Work |
| --- | --- |
| Main thread (client) or tick thread (server) | The only writer of the world. On the client also input, UI, drawing and GPU uploads |
| `JobScheduler` workers | Terrain columns, light, section meshes |
| Region IO threads, world writer thread | Reading saves; encoding and writing them |
| UDP receive thread | Receives datagrams |
| Audio thread | Mixing and output |

On Android the main thread of the client is a thread named `Game`. The UI thread of the system hands input and lifecycle changes over to it.

Data that crosses threads is immutable, versioned or moved through a bounded queue. A job result older than the current version of its target is dropped.

## Server tick

`GameServer.Step` runs these steps in order. The default rate is 20 per second.

1. Receive packets, handle joins and leaves.
2. Queue player intents.
3. Load the regions around players.
4. Tick the world: the phases in [04](04-simulation.md#systems).
5. Send chunks and entity deltas to each client.

`GameServerOptions.TickRate` must equal the tick rate of the hosted world, or `GameServer` throws `ArgumentException`. In the server config, `tickRate` (1..120, default 20) sets both.

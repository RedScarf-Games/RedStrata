# RedStrata

RedStrata is Redscarf Games' code-first framework for voxel games (C#, .NET SDK 11 targeting `net10.0`). A game is an ordinary C# program that references the engine modules; there is no editor. It serves games in a world of columns and cells:

- block games;
- land in steps of 1/256 m, or in smooth slopes ([03](docs/03-world.md#smooth-land));
- games seen from above, without a player body;
- far land up to 16 km ([07](docs/07-client.md#far-land)) and `.glb` models;
- water and other fluids with rules of the game;
- local worlds, and a dedicated server with clients.

It runs huge procedural worlds you can dig, build and simulate, shared by 100–300 players per server. The [goals](docs/01-goals-and-decisions.md) name four targets: Windows x64, Linux x64, Android arm64 and Nintendo Switch.

**Status:** early implementation, not production ready. The modules below have code and tests. Games run on Windows x64 and Android arm64. Linux and Switch support is not finished: there is no platform layer for them in this repository (see [07](docs/07-client.md)). No published NativeAOT build is verified.

RedStrata is open source under the [Apache License 2.0](LICENSE), see also [NOTICE](NOTICE). Unless stated otherwise, contributions are accepted under the same license; the rules for contributors are in [AGENTS.md](AGENTS.md). Third-party code is limited to permissive licenses listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Start here

```
dotnet run --project samples/HelloVoxel
```

This runs HelloVoxel, a small dig and build game, on Windows with OpenGL 3.3. For Android see [08](docs/08-tooling.md#android). See [samples/README.md](samples/README.md) for controls and [09](docs/09-game-api.md) for how to make a game.

## Module map

| Module | Purpose |
| --- | --- |
| `RedStrata.Core` | Math types (`Int3`, `Double3`, `Aabb`, `Fixed`), determinism, logging with a file sink, metrics, work-stealing job scheduler, file system abstraction, binary wire helpers |
| `RedStrata.World` | Layered voxels, chunk layers, generation interfaces, region state, terrain spans, partly filled cells and smooth land |
| `RedStrata.Storage` | Region files, manifest, world directory, schema table, migrations, region streamer, world lock |
| `RedStrata.Net` | UDP transport, crypto provider, datagram sockets, simulated network |
| `RedStrata.Physics` | Swept AABB against voxel collision sources, character controller, `BodyMover` for creatures and items, fluid sampling |
| `RedStrata.Entities` | Archetype ECS and entity handles |
| `RedStrata.Assets` | Asset ids, handles, database, async manager, JSON blob loader, pak sources, `AssetPack`, PNG images, WAV sounds |
| `RedStrata.Assets.Pipeline` | Asset cooking, processors, texture encoders |
| `RedStrata.Mcp` | MCP server over stdio and loopback HTTP, resource registry, sessions |
| `RedStrata.Content` | Content packs, JSON definition loading, `IdMap`, localization (`lang/<locale>.json` string tables) |
| `RedStrata.Simulation` | Scheduler, intents, transactions, events |
| `RedStrata.Hosting` | `HostedWorld`: loading and unloading of idle regions, persistence bridge, collision and fluid sources |
| `RedStrata.Replication` | Entity snapshots and deltas, chunk streaming (`ChunkStreamer`, `ChunkReceiver`), client and server session state |
| `RedStrata.Server` | Dedicated server host (`GameServer`), `IGameModule` and `GameServerContext`, config loading, server identity, MCP world tools (`world.*`), `rs-server` CLI |
| `RedStrata.Meshing` | Platform-agnostic section mesher: face culling, greedy merge, ambient occlusion, optional side colours; stepped and sloped land surfaces; vertex formats in `src/RedStrata.Meshing/VertexFormat.md` |
| `RedStrata.Platform` | `GamePlatform` and the interfaces it is made of: window, OpenGL context, input, touch, lifecycle, displays, clipboard, fonts, audio |
| `RedStrata.Platform.Mobile` | The platform-independent part of a mobile window: game thread handoff, lifecycle and touch input (`MobileSession`) |
| `RedStrata.Platform.Win32` | Windows implementation through system libraries only (no third-party natives): Win32 window, raw mouse, WGL 3.3 core context, clipboard, fonts, winmm audio |
| `RedStrata.Render.GL` | OpenGL 3.3 and OpenGL ES 3.0 renderer: voxel sections with fog and AO, block outline, sky, surface and triangle meshes, transparent materials, lines, cuboid models, off-screen targets, batched HUD with an original 8x8 bitmap font |
| `RedStrata.Lighting` | `VoxelLightField` (sky and block light, solved on workers), `ColumnStreamer`, `MaterialLight` |
| `RedStrata.Audio` | `AudioMixer`, buses, single-producer command ring, `SoundSystem`, `MusicPlayer`; output through `IAudioOutput` |
| `RedStrata.UI` | Immediate-mode widgets, themes, `ScreenStack` |
| `RedStrata.Fonts` | OpenType and TrueType font files (`FontFile`, `FontSet`), read and drawn in managed code |
| `RedStrata.App` | `GameApp`: window loop, fixed steps, input actions, touch controls, `ViewGovernor`, launch options, log and crash reports, screenshots |
| `RedStrata.View` | `WorldView`: meshes and uploads a voxel world kept ready by `ColumnStreamer`; `FarTerrain` |
| `RedStrata.Client` | `RemoteWorld`: joins a server and keeps its land and entities; `PredictedBody`: moves the own player ahead of the server |
| `RedStrata.Gameplay` | `GameWorld`: a saved local world with a generator, player body, digging, building, entities and a world list (`SaveCatalog`) |

The Android projects are in `android/`, with their own solution `android/RedStrata.Android.slnx`: `RedStrata.Platform.Android` (activity, EGL, sound, fonts, clipboard and assets), `HelloVoxel.Android`, `Terraces.Android` and `Delve.Android`.

Example games are in [samples/](samples/README.md): HelloVoxel (smallest), Terraces (land-shaping seen from above, with the server `Terraces.Server`), Delve (survival game) and Sandbox (dedicated server and bot).

## Build and test

```
dotnet build RedStrata.slnx
dotnet run --project tests/RedStrata.Tests
```

`RedStrata.slnx` does not include `android/`. Each module has its own test project. [08](docs/08-tooling.md) covers the Android build, tests, the dedicated server (`rs-server`), the asset cooker (`rs-cook`) and the MCP server.

## Documents

| # | Document | Contents |
| --- | --- | --- |
| 01 | [Goals and decisions](docs/01-goals-and-decisions.md) | Goals, technical decisions, principles |
| 02 | [Architecture](docs/02-architecture.md) | Module dependencies, threads, server tick |
| 03 | [World](docs/03-world.md) | Voxel layers, generation, determinism, fluids |
| 04 | [Simulation and content](docs/04-simulation.md) | Entities, systems, intents, content packs |
| 05 | [Networking](docs/05-networking.md) | Transport, handshake, replication |
| 06 | [Persistence](docs/06-persistence.md) | Save files, commits, loading and unloading |
| 07 | [Client](docs/07-client.md) | Platform, rendering, meshing, light, audio |
| 08 | [Tooling](docs/08-tooling.md) | Build, tests and tools |
| 09 | [Making a game](docs/09-game-api.md) | The game API and its rules |

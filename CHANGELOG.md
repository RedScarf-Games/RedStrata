# Changelog

Changes that a user of the engine or a player can notice. The newest version comes first. Before 1.0 any version may change the API, save files and the network protocol.

## Unreleased

The first release, planned as 0.1.0, for Windows x64 and Android arm64.

### Added

- The code-first framework: a game is a C# program that references the engine modules, with `GameApp`, `GameWorld` and `WorldView` as its base.
- Voxel worlds with generation, digging and building, lighting, fluids, physics and entities, saved on disk. A world of an older format is copied before it is upgraded. A world gets save format 3 only when it stores a partly filled cell or data of a game for a region, else it keeps format 2.
- Land that ends inside a cell, for materials with `MaterialFlags.Layered`: real heights in collision, raycasts, saves and on the network, with `TryGetSurface`, `TryGetSurfaceRange` and `SetSurface` for earthwork, `LandUndo` to take it back, and `HeightGenerator.SurfaceAt` to generate it.
- `MaterialFlags.Smooth` and `SmoothLand`: the rule that joins such heights into slopes. Bodies walk and rest on them, and rays hit them, with `SurfaceNormal` for the normal.
- Drawing of such land in steps, or as slopes for a `Smooth` material, with `SteppedMesher`, or in another way with an `ISurfaceMesher` of the game.
- `FarTerrain`: the land of the generator beyond the loaded area, 4 km away by default and up to 16 km.
- A camera that looks at a point from above, `OrbitCamera`, with a perspective or a parallel view, and a pointer for mouse and touch.
- Cooked `.glb` models, instanced meshes, lines and transparent materials.
- Solid objects that are not made of cells, such as buildings.
- Data of a game that is saved with each region: `IRegionData`.
- Fluids of a game that move in another way: `IFluidRule`.
- The dedicated server `rs-server` with encrypted UDP networking and LAN discovery.
- `RedStrata.Client`: `RemoteWorld` joins a game server and keeps its land and entities, `PredictedBody` moves the own player without waiting for the server.
- For a game with a server: intents, inputs that a lost packet does not hold up, and replicated entities of the game. The server refuses a client with other materials, flags of materials or height range.
- `GameServerContext.AdmitPlayer` and `RemoteWorldOptions.Login`: a game decides itself who joins, by a key, a token or a password.
- `JoinDecision.Wait` to answer a login later, `JoinDecision.Accept(replace: true)` to take over from an old connection, and `GameServerContext.Kick` with a reason that the client gets.
- `GameServerContext.PauseWorld` lets the world of a server stand, `Post` runs an action of another thread between two steps, and `RequestSave` saves at once.
- `GameServerContext.Send` and `RemoteWorld.MessageArrived`: messages of a game from the server to a player.
- `GameServerOptions.MaxNameBytes` and `IntentsPerTick`. A world stores up to a million player records and 1024 kinds of region data.
- Asset cooking with `rs-cook`, user interface, OpenType and TrueType fonts, sound and music.
- Windows support with OpenGL 3.3, and Android support with OpenGL ES 3.0 and touch controls.
- Log files, crash reports and an error message when a game stops.
- Pausing when a game goes to the background or the computer sleeps, and recovery after the graphics or the sound device is lost.
- The sample games HelloVoxel, Terraces and Delve, and the server samples Terraces.Server and Sandbox.
- `tools/scripts/publish-windows.ps1`, which makes zips of HelloVoxel, Terraces and Delve that run without an installed .NET.
- Checks on GitHub: the Windows build, the fast tests and the Android build.

### Known limits

- Linux and Nintendo Switch have no platform layer in this repository.
- Gamepads do not work.
- A server does not send the levels of moving fluids or the region data of a game.
- The Windows programs are not signed, so Windows may warn at the first start.

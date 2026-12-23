# Samples

HelloVoxel, Terraces and Delve run on Windows and Android. [08](../docs/08-tooling.md#android) says how to build and run them on Android, where they are played by touch.

## HelloVoxel (the smallest game)

The smallest voxel game on RedStrata. Walk, dig and build on rolling hills. Start here. [09](../docs/09-game-api.md) explains its code and the API. On Windows it needs OpenGL 3.3:

```
dotnet run --project samples/HelloVoxel
```

Controls:

| Input | Action |
| --- | --- |
| W A S D | Walk |
| Left Shift | Run |
| Space | Jump |
| Mouse | Look |
| Left button | Dig |
| Right button | Place a brick |
| Esc | Menu: continue, or save and quit |

On a touch screen the left side of the screen is a stick (push it far ahead to run), a finger on the rest looks around, a tap places a
brick, holding digs, and there are buttons for jumping and the menu.

`HelloGame.cs` is the game and names no platform. `Program.cs` starts it on Windows, `android/HelloVoxel.Android` on Android.

Options (pass them after `--`):

| Option | Meaning |
| --- | --- |
| `--save <dir>` | Save directory. Default `save`. Relative paths of all options start in the data directory `hello-voxel` |
| `--seconds <1..3600>` | Unattended run: the player walks forward and hops, then the program exits. Keyboard and mouse input is ignored, and the window is hidden |
| `--show` | Shows the window of an unattended run |
| `--screenshot <file.png\|file.bmp>` | Write the last view on exit |

Block edits are kept in the save directory. The player position is not saved. The log and crash reports are in `hello-voxel/logs`. On exit the program prints frames, FPS, section count and position.

## Terraces (a game without a player body)

A small land-shaping and building game: a camera over hills in steps of a quarter metre, and a pointer that digs, raises, makes roads and
puts up buildings, and springs whose water runs down the hills. It shows layered materials, `OrbitCamera` with a parallel view, `Input.Pointer`, ground with GLSL of the game, buildings
as entities with solid boxes, data of the game for a region, a fluid rule of the game, cooked models and `FarTerrain`. Start here for a game seen from above.

```
dotnet run --project samples/Terraces
```

| Mouse and keyboard | Touch | Action |
| --- | --- | --- |
| Left button: click or drag | One finger: tap or drag | Use the tool |
| Middle button, W A S D | Two fingers | Move |
| Right button, Q E | Two fingers | Turn; the mouse also tilts |
| Wheel | Two fingers | Zoom |
| 1 to 6 | Dig, Raise, Road, Build, Water, Remove | Choose the tool |
| - and = | - and +, < and > | Brush size, 1 to 16 m, the kind of building, or spring and drain |
| R | Turn | Turn the building by a quarter |
| Z | Undo | Undo the last action: its land, roads, buildings, springs and drains |
| V | Flat, 3D | Switch between parallel and perspective view |
| Esc | Menu | Continue, save and quit, or change between steps and slopes |

- **Dig and Raise.** A stroke has one level: the next half metre below or above the ground where it began. It cuts or fills every column it
  touches to that level, so a long drag makes a terrace. The outline shows the brush, and stronger colour shows the columns that would change.
- **Build.** The building under the pointer is green where it may stand. Otherwise it is red, and the text at the top says why: another
  building, a road, water or ground that is too steep. The land under it becomes level. A click builds it, and so does the end of a drag.
- **Water.** A click puts a spring or a drain on a column. A spring gives 2.5 m3 a second until there is a metre of water over it; a drain takes
  all that reaches it. Water flows to lower columns, falls over steps and fills hollows. Dig a ditch to lead it, raise a wall to hold it.
  Nothing is built where it stands, but it may run over roads and into buildings. Undo takes back a spring, not the water that has run.
- **Remove.** A click removes a building. On the ground the tool removes roads, springs and drains.

| File in `samples/Terraces.Game` | Holds |
| --- | --- |
| `Land.cs` | Materials and terrain generator, and what the world saves. |
| `IVillage.cs` | All that the app asks of the game. The app does not know whether it plays here or on a server |
| `Village.cs` | The game itself: puts the rules below together. They need no window, so `tests/Terraces.Tests` runs them |
| `Earthworks.cs` | Strokes that dig, raise and make roads |
| `Heights.cs` | Where the ground is that the player sees: on steps and on slopes |
| `Builder.cs` | Where a building may stand, and levelling the land under it |
| `Building.cs`, `Buildings.cs` | The kinds of buildings, and the buildings as entities and solid objects |
| `Roads.cs` | The columns with a road, an `IRegionData` |
| `Water.cs` | The volumes of water, springs and drains: an `IFluidRule` that moves them and an `IRegionData` that saves them |
| `History.cs` | One undo for land, roads, buildings, springs and drains, with `LandUndo` |
| `GroundLook.cs` | GLSL of the ground: colours, height lines, roads and the brush |
| `WaterLook.cs`, `SlopeWater.cs` | Meshes and GLSL of the water, a transparent material. The second one has the mesh for slopes |
| `VillageLook.cs`, `Scenery.cs` | Drawing of buildings and outlines, trees and stones |
| `TerracesApp.cs`, `TerracesApp.Tools.cs` | The game: input, camera, order of drawing, and what a click and a drag do |
| `TerracesApp.Hud.cs`, `TerracesApp.Demo.cs` | Buttons and menu, and what an unattended run shows |
| `Online/` | Only for playing on a server: the player, the orders, the client and joining. The server is `samples/Terraces.Server` |

The water lies on the columns of the land as volumes in 1/65536 m3, so none is lost or made in rounding, and the same land always gives the
same water. A step works on at most 64 chunks where something moves; resting water costs nothing. The game draws its surface itself, because
the fluid layer of the voxel world knows only full cells, and the ground here has steps of 1/256 m. So moving water never remakes the land.

**Steps and slopes.** The land has steps. With `--smooth`, or with "Land with slopes" in the menu, the same save opens with slopes: the materials
get `MaterialFlags.Smooth`, which only changes how the stored heights are read. The tools go on setting one height for each column. What lies on the
ground, such as trees, the outline of the brush, the shore of the water and the plan of a building, asks `Heights` where the slope is. A building on
slopes levels one more column on each side, so its floor is level up to the walls. The game always starts with steps, also when the last one had slopes.

To add a kind of building, put its `.glb` into `Content/models` and add a line at the end of the list in `Building.cs`. Boxes in the file whose
nodes have names like `solid:walls` are what bodies and the pointer hit; one of them has to cover the whole footprint. The build cooks
`Content` with `rs-cook` into `artifacts/terraces/terraces.rspak` and copies it next to the game as `content/terraces.rspak`. The models here
come from `tools/terraces-assetgen`:

```
dotnet run --project tools/terraces-assetgen -- samples/Terraces.Game/Content/models
```

`samples/Terraces` holds only the start on Windows, `android/Terraces.Android` the start on Android. The options are those of HelloVoxel; relative paths start in the data directory `terraces`.
A run with `--seconds` builds a village beside a stream and shows both views. It uses the save directory with `-demo` at the end of its name, so it leaves the
player's land alone. With `--screenshot a.png` it writes the parallel view there and the other one to `a-perspective.png`.

### Terraces on a server

```
dotnet run --project samples/Terraces.Server -- C:/worlds/village
dotnet run --project samples/Terraces -- --join "127.0.0.1:27600#<key>" --name Ann
```

The server prints the whole line with its key. Escape ends the joining, and if it fails, the game says why. The server listens only on this machine unless you give it another
address: with `0.0.0.0` others can join, at the address of the machine and with the same key. It stops with Ctrl+C. It keeps its key as `identity.key` in the world directory. Keep that file to yourself: who has it can pass for your server.

- **Orders.** The client sends what the pointer does as an `Order`: begin a stroke, move, end, build, remove, undo. The server plays it with
  the same `Village` as the offline game. The client changes nothing itself, so a stroke is seen after one trip to the server and back.
- **What the server checks** (`VillageModule.cs`): a player works at most 128 m from where they are, with a brush of 1 to 16 m, on at most
  25,600 columns a second, on loaded land. Any other order is dropped and counted.
- **What the client gets.** Land comes with the chunks. Buildings and roads are replicated entities; a road entity holds the roads of 64 x 64 columns.
  A client gets up to 256 of them, the nearest within 200 m, and one that stays as it is costs nothing.
- **Undo** is per player. It leaves what others have built, and the land under it stays level.
- **Slopes.** `Terraces.Server <world directory> --smooth` has slopes, and then its players need `--smooth` too. The server compares the
  flags of the materials, so it refuses a client with land of the other shape, and the game says what to do.
- A player who comes back under the same name is where they were.

Limits: there is no water, so the client has no Water tool. The Android app plays offline only.

## Strata Delve (singleplayer 3D game)

An original singleplayer survival game on RedStrata. Dig down through the strata and craft tools
(Wood, Stone, Copper, Iron, Ember). Survive hunger, falls, lava, drowning and cave mobs. The game has a day and
night cycle, torches and voxel lighting, and furnaces. Mine the Ember Heart near y -58 with an Ember pickaxe to
win, then keep playing. No networking. Window, sound and files come from a
`GamePlatform`; only `Program.cs` names Windows. Design: `samples/Delve/DESIGN.md`.

Delve is a `GameApp` with a `WorldView` ([09](../docs/09-game-api.md)). Terrain generation, lighting and section meshing run on `JobScheduler` worker threads (cores - 1, 1..16). GPU uploads stay on the main thread. The maximum view distance is 20 chunks. Terrain surface heights are whole blocks. A ledge is 1 m high and needs a jump.

```
bash tools/scripts/build-delve-assets.sh   # optional
dotnet run --project samples/Delve -c Release
```

The script generates 108 textures and 29 sounds and music tracks with `tools/delve-assetgen` and cooks them into
`artifacts/delve/delve.rspak`. The build copies it next to the game as `content/delve.rspak`; without it the game generates the same assets in memory.

| Input | Action |
| --- | --- |
| Mouse | Look |
| W A S D | Move |
| Space / Left Ctrl / Left Shift | Jump / sprint / sneak; in water and lava: swim up / swim faster / dive |
| Left mouse (hold) | Attack or dig |
| Right mouse | Use, place, eat, open a station |
| 1-9, mouse wheel | Select hotbar slot |
| E | Inventory |
| Esc | Pause |
| F3 / F2 | Debug overlay / PNG screenshot in the saves root |

On a touch screen:

| Touch | Action |
| --- | --- |
| Left side | Stick: walk; push it beyond the ring to sprint |
| Drag elsewhere | Look |
| Tap / hold | Use, place, eat, open a station / attack or dig |
| Hotbar | A tap selects the slot |
| Jump, Sneak, Bag, Menu | Buttons; Sneak stays on until the next tap. Back is Menu too |
| In the inventory | A tap takes or puts a stack, a long press takes half or puts one. On a recipe a long press crafts as many as possible |

There the render distance of the settings is the upper limit: the game lowers it, down to 3 chunks, while the phone is too slow or too hot.
The world is saved once a minute of play, when the pause menu opens, when the game goes to the background and at the end. If a save fails, a red line at the top of the screen says so until a later save works.

| Option | Meaning |
| --- | --- |
| `--save <dir>` | Play the world in this folder directly, skipping the menu |
| `--world <name>` | Create or open `saves/<name>-<seed>` directly, skipping the menu |
| `--saves <dir>` | Folder for worlds, settings and logs (default `./saves`) |
| `--pak <file>` | Cooked asset pak (default `content/delve.rspak` next to the executable) |
| `--screen <name>` | Open `menu`, `pause`, `settings` or `inventory` at start (for screenshot checks) |
| `--at heart` | Start on the Ember Heart (debug) |
| `--size <w>x<h>` | Window size in pixels (default 1280x720) |
| `--touch <density>` | The window acts as a touch screen with this many pixels per dp, the mouse as a finger. For layout checks, for example `--touch 2.6 --size 2400x1080` |
| `--mute` | No audio |
| `--seed <n>` | World seed (default 20261219) |
| `--seconds <n>` | Timed automated run, up to 86400 seconds. The window is hidden |
| `--show` | Shows the window of a timed run |
| `--autoplay` | Scripted play |
| `--screenshot <file.png\|file.bmp>` | Write a screenshot when the run ends |

Saves live in `saves/<name>-<seed>/` (world and player record v3: cursor, hasWon, selected slot). Settings are
in `saves/settings.json`; a file that cannot be read is kept as `settings.json.bad` at the next change. The log `game.log` and crash reports are in `saves/logs`.

Projects: `samples/Delve.Game` (rules, generation, saves; tests in `tests/Delve.Game.Tests`), `samples/Delve`
(window, loop, HUD) and `samples/Delve.Assets` (deterministic asset generator).

Limits: worlds from before
format v2 cannot be opened (a message is shown). Debug builds are much slower than Release.


## Sandbox

`Sandbox.Server` hosts the `Sandbox.Game` module. `Sandbox.Bot` joins a server with `RemoteWorld`, walks a deterministic pattern and digs blocks.

| File in `samples/Sandbox.Game` | Holds |
| --- | --- |
| `Walker.cs` | The player: its component, the input of one step and the rules of walking. Server and client run the same rules, so the client moves at once |
| `SandboxProtocol.cs` | What both sides agree on: the network settings and the intents Dig and Place |
| `SandboxModule.cs`, `EditSystem.cs` | The server side: takes input and intents, checks them and changes the blocks |

Build both from the repository root:

```
dotnet build samples/Sandbox.Server
dotnet build samples/Sandbox.Bot
```

### One server and two bots locally

1. Create a config and start the server. It prints how to join: its address and the fingerprint of its key.

   ```
   dotnet run --project samples/Sandbox.Server -- --create-config sandbox.json
   dotnet run --project samples/Sandbox.Server -- --config sandbox.json
   ```

   Omit `--run-seconds` to run until Ctrl+C. Add `--run-seconds N` to stop after N seconds.

2. Start bot A with the address that the server shows. From another machine, put the address of the server in place of 127.0.0.1:

   ```
   dotnet run --project samples/Sandbox.Bot -- --connect "127.0.0.1:27500#<64-hex>" --name botA --run-seconds 30
   ```

3. Start bot B, either pinned the same way or discovered on the LAN:

   ```
   dotnet run --project samples/Sandbox.Bot -- --connect "127.0.0.1:27500#<64-hex>" --name botB --seed 2 --run-seconds 30
   dotnet run --project samples/Sandbox.Bot -- --lan --name botB --seed 2 --run-seconds 30
   ```

### Bot options

| Option | Meaning |
| --- | --- |
| `--connect address[:port]#fingerprint` | IP address of the server and the fingerprint of its key, 64 hex characters. |
| `--lan` | Discover a server on the LAN and use the first one found. |
| `--name <name>` | Letters, digits, `_` or `-`, 1 to 32 characters. |
| `--run-seconds N` | Run for N seconds, 1 to 3600 (default 30). |
| `--seed N` | Seed for the deterministic walk (default 1). |

Exit codes: the server returns 0 on a clean stop, 1 on config error and 2 on usage or I/O error. The bot returns 0 on success, 1 on join or discovery failure or a lost connection, and 2 on usage error.

Spawning: players spawn on the surface of the column at x=8, z=8, found by scanning down from the top of the world. If no solid block is found, they spawn at y=64.

Logs: the server writes at most one `edits last Ns: dig=N place=M rejected=K` line per second while edits are queued. `rejected` counts edits dropped because the queue was full, the player was missing, or the target was out of reach.

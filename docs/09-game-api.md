# 09 — Making a game

A game is a C# program that derives from `GameApp`. The XML comments in the source are the full API reference. This document gives the overview and the rules.

## HelloVoxel

[`samples/HelloVoxel`](../samples/HelloVoxel) is a complete dig and build game in two files. Start by reading it. [samples/README.md](../samples/README.md) has the controls.

`BlockSet.Add` registers a block with a key and a colour. Saved worlds store the keys, so blocks may be added, reordered and removed later; [06](06-persistence.md#changes-to-a-game) tells what happens to removed ones. Do not rename a key. A `HeightGenerator` needs two methods:

```csharp
internal sealed class Hills(BlockSet blocks) : HeightGenerator("hello:hills", 1)
{
    private readonly MaterialId _grass = blocks.Add("hello:grass", 0x5CA840);
    // dirt and stone the same way

    protected override int HeightAt(ulong seed, int x, int z) =>
        16 + (int)(Noise.Fbm2(seed, x / 48.0, z / 48.0, octaves: 3) * 14);

    protected override MaterialId BlockAt(ulong seed, int x, int y, int z, int depth) =>
        depth == 0 ? _grass : depth < 4 ? _dirt : _stone;
}
```

The generator must be deterministic ([03](03-world.md#determinism)). Raise its version when the output changes.

`GameApp` calls these methods:

| Method | When | Use it for |
| --- | --- | --- |
| Constructor | Before the window opens | Settings and input bindings |
| `OnLoad` | Once, when the window is ready | World, view and player |
| `OnLoading` | After `OnLoad` and then every frame until it returns true | Waiting, for example for a server: see below |
| `OnFrame` | Every frame | Looking, clicks, `WorldView.Update` |
| `OnStep` | Fixed steps, 60 per second by default | Movement and simulation |
| `OnDraw` | After the steps, not while minimised | Camera, world and HUD |
| `OnSuspend` | The app may not come back: see below | Saving |
| `OnResume` | After `OnSuspend`, when the game goes on | Undoing what `OnSuspend` stopped |
| `OnMemoryLow(critical)` | The system needs memory | Dropping what can be made again |
| `OnGraphicsReset` | The OpenGL context is replaced | Own OpenGL objects |
| `OnExit` | After a normal end | Saving |

The program passes its platform to `Run`:

```csharp
return new HelloGame().Run(Win32Platform.Create("hello-voxel"), args);
```

On Android an activity derived from `GameActivity` runs the game and supplies the platform.

`Run` understands `--save <dir>`, `--seconds <1..3600>`, `--screenshot <file>` and `--show`. It returns 0 for success, 1 for failure and 2 for bad arguments. On Android a debuggable build takes these options from the intent extra `args`, separated by spaces, and a release build takes none.

A game adds options of its own in `GameSettings.Options`. They appear in the help that a wrong argument prints. An option that nobody declared is refused.

```csharp
private static readonly LaunchOption Join = new("--join", "address:port", "Plays on a server.");
private static readonly LaunchOption Peaceful = new("--peaceful", null, "No enemies.");    // without a value

public MyGame() : base(new GameSettings { Title = "My game", Options = [Join, Peaceful] }) { }

// from OnLoad on
string? address = Launch.ValueOf(Join);    // null if it was not given
bool peaceful = Launch.Has(Peaceful);
```

## Platform and lifecycle

`GamePlatform` is what a system gives a game: a name (`windows` or `android`), the window factory, assets, and optionally sound, fonts, clipboard, a data directory, a log and an error dialog. `Win32Platform.Create` makes the one for Windows. Saves, screenshots and logs start in the data directory; on Android it is the private files directory of the app. `Run` also takes a window factory alone, which gives a game without sound, fonts and clipboard.

- `OnSuspend`: save here, because the process may be killed afterwards. It comes when an Android app leaves the screen, and on Windows at log off, shutdown or sleep. Do not use OpenGL. On Android there are about 4 seconds. `OnExit` is not called when the system ends a suspended game.
- `OnResume`: the game goes on.
- `OnMemoryLow`: free what can be made again. A `Governor` has stepped down already. When `critical` is true, save too.
- `OnGraphicsReset`: the engine has restored its own objects. Create again only the OpenGL objects that you made outside the engine classes. Their old handles are not valid.

**Loading over several frames.** A game that has to wait overrides `OnLoading` and returns false until it can begin. The window stays alive meanwhile.

```csharp
protected override bool OnLoading(double dt)
{
    _server.Update();
    if (_server.CloseReason is { } reason)
    {
        Fail(reason);       // the player sees this text after the window has closed
        Quit();
        return false;
    }

    if (_server.State != RemoteState.Playing) return false;
    SetUpTheView();
    return true;
}
```

- The first call comes right after `OnLoad`, before the first picture. If it returns true, there is no loading.
- Until it returns true, only `OnLoading` and `OnDrawLoading` are called. `OnFrame`, `OnStep`, `OnDraw`, `OnSuspend`, `OnResume`, `OnMemoryLow` and `OnExit` never see a half loaded game. What was given to `Own` is disposed in any case.
- `OnDrawLoading` shows `LoadingText` in the middle of a dark window. Override it for a screen of your own, with engine classes only: an `OnGraphicsReset` comes when the game is ready.
- The mouse is free. Escape, the back button of a phone and closing the window end the game with code 0.
- The time counts in `Elapsed` and for `--seconds`. A run with `--seconds` that ends while loading fails.

**Log and crash report.** With `GameSettings.LogDirectory` set, the game writes `game.log` there, in the data directory, and a `crash-<time>.txt` report when it fails. A `LogSink` in the settings replaces `game.log`. An empty directory turns both off.

**Window.** A desktop window is also an `IDisplayWindow`: `SetMode` switches between `Windowed` and `Borderless` (full screen without a change of display mode), and `VSync` can be set while running. `GameSettings.VSync` gives the start value.

## Input, frame time and view distance

**Touch controls** are in `InputMap.Touch`. There is a stick on one side, a look area and buttons. They press keys and mouse buttons, so actions work without touch code. By default the stick is W A S D, a tap is the right mouse button, holding is the left one, and there are Jump (Space) and Menu (Escape) buttons.

- `SetStick`, `SetLook`, `Add` and `Clear` change the layout. There are at most 16 buttons.
- Call `BeginReserve` and `Reserve` every frame for UI areas (at most 32). Fingers there go to the UI. While a menu is open only `InMenu` buttons stay.
- `Enabled`, `Opacity`, `Size`, `LookSensitivity` and `LeftHanded` are player settings. `Available` says that the window has touch; it is known from the first frame, not in `OnLoad`.
- `InputMap.AxisValue(positive, negative)` gives -1 to 1 and follows the stick when the two actions are its opposite directions.

**Pointer.** `Input.Pointer` is the mouse or the fingers of a game with a free cursor. Set `Input.CaptureMouse = false` and call `Input.Touch.UsePointerLayout()`: no stick, no jump button, and a finger on the world is the pointer. Read it in `OnFrame`.

- `Over` is `None`, `World` or `Ui`. UI is what the game marks with `Input.Touch.Reserve` every frame, for the mouse too, and everything while a menu is open. A press belongs to what it began on until its release.
- `Clicked` is a press that was no drag, pinch or hold. `Dragged` is true while the left button or one finger drags; the drag began at `StartX` and `StartY`. A tool acts on these two, not on `Pressed`, which may still become a pinch.
- `PanX`, `PanY`, `Pinch`, `Turn` and `Tilt` of `InputMap` are the movement of the world in this frame. The left and the middle button pan, the right one turns, the wheel and two fingers zoom. `BindPan` and `BindTurn` choose other buttons. One finger counts as the left button, so `BindPan(MouseButton.Middle)` leaves left drags and one finger to a tool. Two fingers always move the world.
- `Pointer.Ray(camera, out origin, out direction)` is the line for a ray cast. `Pointer.TryGetLevel(camera, height, out point)` is where it meets a level plane. It returns false at the horizon and above it, when the plane is behind the viewer or beyond `Far`, and while the window is minimised.

**`OrbitCamera`** looks at a point from a distance. In `OnFrame` call `Control(Input, width, height)`, which keeps the ground under the pointer, then `Update(dt)`. In `OnDraw` take the view from `ToCamera(width, height)`.

```csharp
_camera.LimitDistance(10, 90);
_camera.GroundHeight = (x, z) =>        // once, in OnLoad
    _world.Voxels.TryGetSurface((int)Math.Floor(x), (int)Math.Floor(z), out Fixed top, out _) ? top.Metres : null;
```

- `Focus`, `Yaw`, `Pitch` and `Distance` are the goal, and what is shown follows smoothly. `Snap` shows the goal at once, for example after a jump to a far place. `Move` is for keys. `Orthographic` switches to a parallel view of the same size.
- With `GroundHeight` the camera sets the height of `Focus` itself. The view follows softly, so steps in the ground do not shake it. Return null where the land is not loaded: the last height stays, and the first known height is taken at once. Without the function the game sets the height.

**Slow and hot devices.** On a touch device `GameApp` draws at most 24 frames per second while the device is severely hot, and then goes back to the limit that the game had. A game that can see less far also sets `Governor`:

```csharp
Governor = new ViewGovernor(minRadius: 3, maxRadius: 8, frameRate: 60);   // in OnLoad
_world.Columns.Radius = Governor.Radius;                                  // in OnFrame
```

- `GameApp` gives it the time of every drawn frame and the heat, and lets it step down when memory is short. The radius falls when frames take too long and comes back when there is time to spare.
- On a desktop nothing of this happens: the radius stays at the maximum.
- `Governor = null` stops the governor, for example while a world loads. `GameSettings.SpareDevice = false` switches off all of it, the frame limit too. A game then calls `ViewGovernor.Update` itself.

**`WorldViewOptions.FrameMs`** (8 by default) limits one `WorldView.Update`. Each kind of work still does one item. A phone needs less, such as 4.

**Removed content.** `WorldView` draws a cell whose saved material, block or fluid the game no longer registers as glowing magenta. `BlockLooks` delegates are not asked about such cells.

## Main types

| Type | Purpose |
| --- | --- |
| `GamePlatform`, `TouchControls`, `PointerState`, `OrbitCamera`, `ViewGovernor` | See above |
| `GameApp`, `GameSettings`, `InputMap` | Window, loop, input. `Own` disposes an object when the game ends |
| `GpuModel` | A cooked model on the graphics card, see Models |
| `GameWorld` | A saved world: loading, saving, simulation, `Raycast`, `Pick`, `TryDig`, `TryBuild`, `CreateMover` |
| `RemoteWorld`, `PredictedBody` | The world of a server and the own player in it, see Playing on a server |
| `ColumnStreamer` (`GameWorld.Columns`) | Keeps terrain and light ready around the player |
| `WorldView`, `BlockLooks` | Mesh and draw the columns of a streamer |
| `FarTerrain` | Draws the natural land beyond the `WorldView`, see Far land |
| `Player`, `PlayerSettings` | Player body, look and movement |
| `BodyMover` | Moves a box, for creatures and items |
| `UiContext`, `ScreenStack` | Widgets and menus. Set `InputMap.MenuOpen` from `ScreenStack.IsOpen` |
| `SoundSystem`, `MusicPlayer` | Sound and music |
| `FontFile`, `FontSet` | Font files for the HUD and the UI |
| `AssetPack` | Reads textures and sounds from a cooked pak |
| `Png`, `Bmp`, `Wav` | File formats |
| `SaveCatalog` | Lists and creates the worlds of a game, lists their copies and goes back to one |
| `FileLogSink` | Writes warnings and errors to a file |

- `WorldOpenException.Reason` says why a world did not open: `InUse`, `Damaged`, `Incompatible`, `Newer` or `Unavailable`. `Newer` means that the player needs the newer version of the game.
- `WorldView` needs a streamer with workers, and a streamer takes one view at a time. The view does not own the renderer, the streamer or the world. Dispose it before the renderer.
- Light is not deterministic, so rules must not depend on it across machines. `TryGetLight` is false until the column and its neighbours are solved. Adding or removing an object does not update light.
- `GameWorld.Attach` wraps a world that a server owns. `Step`, `Save` and `Jobs` then throw.

## Rules

**Order of a frame.** (1) `PumpEvents`. (2) Focus, capture and actions. (3) `OnFrame`. (4) `OnStep` while a full step is pending. (5) `OnDraw`. (6) Requested screenshot. (7) Swap. A close request or `Quit` ends the loop after the current frame. The clock starts when `OnLoad` returns. While the game loads, `OnLoading` stands for (3) and (4), and `OnDrawLoading` for (5).

**Fixed step.** At most 0.25 s is added per frame, so a stall slows the game down instead of running hundreds of steps. `StepAlpha` is 1 when there are no steps. Put movement and simulation in `OnStep`. Put looking, clicks and `WorldView.Update` in `OnFrame`.

**Drawing.** `VoxelRenderer.Render` clears the target. To draw anything before it, use `BeginFrame` and `clear: false`, see [Rendering](#rendering).

**Edges.** A press is latched until a step has seen it, so a tap shorter than a step still jumps, and only once. Several presses between two steps count as one. Losing focus or the mouse clears all latches.

**Mouse capture.**
- With `CaptureMouse` true, the mouse is captured on the first frame and when the property goes from false to true, if the window has focus.
- Focus loss frees it. With `EscapeQuits`, Escape frees it too, or quits if it is already free. That press is used up. After either, a click captures it again.
- The click that gives the window focus back captures the mouse at once.
- With `EscapeQuits = false`, Escape is an ordinary key and stays with the game.
- While `CaptureMouse` is true and the mouse is free, every action reads as not held.
- The click that captures the mouse or brings the focus back is swallowed: its button reads as up until released, and look motion is 0 for that frame.
- With `CaptureMouse` false (menus), actions work without capture. The refocus click is still swallowed.
- An unattended run never captures the mouse, and every action reads as not held.

**Minimised window.** Width or height 0: no `OnDraw`, no swap, a 10 ms sleep per frame. `OnFrame` and `OnStep` continue. A screenshot due at the end of the run then fails and `Run` returns 1.

**Loading and meshing.**
- Loading saved chunks raises no `CellEdited`. A section is therefore built only when its column and all 8 neighbours are ready: saved data, terrain cache and light.
- The view radius is given once, in `GameWorldOptions.ViewRadius`. `Columns.Radius` can lower it.

```csharp
var world = GameWorld.Open(new GameWorldOptions(dir, seed, materials, generator) { ViewRadius = 8 });
var view = new WorldView(renderer, world.Columns, looks);
```

- Call `view.Update(focus)` once per frame. What is nearest to the focus is built first: the eye of a player, or the ground in front of a camera that is far away.
- Land of a `Layered` material has the look `VoxelRenderMode.Surface` and is drawn in steps up to its height, or as slopes if the material is also `Smooth`. That needs nothing else from the game. `WorldViewOptions.SurfaceMesher` replaces the built-in `SteppedMesher`; each worker context gets an instance of its own. Such a mesher gets the shape of smooth land from `SurfaceInput.TryCopyBlock` and `SmoothLand`. A game that uses `SectionMesher` without a view passes it the `MaterialRegistry`. `Renderer.SurfaceMaterial` sets the look. `BlockLooks.CreateColorTexture(Gl)` gives it the colours of `BlockLooks.FromColors`; read them with `texture(uTex0, vec3(0.5, 0.5, float(s.layer)))`.
- The sections that an edit changes appear together in one frame. An edit of more than 256 sections, such as a brush wider than about 130 m, is shown in parts.
- `Player` and `Teleport` block until the area is loaded. After that `Step` loads as the focus moves. `Player.Step` holds still while its column is not loaded.
- An edit dirties every section that touches the cell or its neighbours, diagonals included, because corner shading reads them.
- Each section has a version. A job result older than the version is dropped and the section is queued again. Nearest sections go first, and those within 32 cells get high job priority.
- A failed mesh job is logged and retried after 1 s. After three failures the section waits for the next edit.

**Fonts.** The HUD starts with a font of the system: Segoe UI on Windows; on Android `fonts/regular.ttf` of the assets, or else Roboto. Where there is none it uses its built-in 8x8 font. `Hud.SetFont(null)` in `OnLoad` chooses that one, for a pixel look. To use an OTF or TTF file:

```csharp
var fonts = new FontSet();
fonts.Add("Game", FontFile.Load(bytes));   // from a pak: register FontLoader, then load a FontFile
Hud.SetFont(fonts, "Game");
```

`AddFallback` supplies characters that the font lacks. `new FontSet(system)` also opens the fonts of the system.

**Damaged regions.** They refuse edits and are listed in `DamagedRegions`. They do not make `Save` fail. A region with a temporary read error is not shown or editable until a retry succeeds. The rest is in [06](06-persistence.md#save-behaviour).

**Opening.** `GameWorld.OpenedPreviousSave` is true when the newest save was lost and the one before was opened; tell the player. A world of an older save format is copied and upgraded first. This can take seconds on a phone, so show `GameWorldOptions.UpgradeProgress`. It is called on the thread that opens the world.

**Later versions.** Set `GameWorldOptions.SaveVersion` and raise it when your own data changes, so that an older version of the game refuses the world. Store keys, not ids, in components and player records. A changed generator needs the old one beside it. All rules are in [06](06-persistence.md#changes-to-a-game).

**Worker threads.** `GameWorldOptions.WorkerThreads` limits the threads of the world. 0 takes one per core and leaves one for the game.

**Surface heights.** Land of a material with `MaterialFlags.Layered` can end inside a cell, in steps of 1/256 m. Collision and raycasts use that height. `GameWorld.Voxels.TryGetSurface` reads it and `SetSurface` cuts or raises the land, for example to level a building site; load the area first. A generator gives such heights as the fraction of `ColumnSample.Surface`. A `HeightGenerator` overrides `SurfaceAt` instead of `HeightAt` for that. Land of every other material fills its cells, also when the generator gives a fraction. With `MaterialFlags.Smooth` as well, the heights are joined into slopes, on which bodies walk; `RaycastHit.SurfaceNormal` and `PickHit.SurfaceNormal` give their normal. [03](03-world.md#partly-filled-cells) has the rules.

**Undoing earthwork.** `LandUndo` keeps the columns that an action changes, for example a stroke of a brush:

```csharp
_undo.Begin();                               // _undo = new LandUndo(world)
if (_undo.Remember(x, z))                    // before each change; false: the land is not loaded, leave it
    world.Voxels.SetSurface(x, z, level, fill);
_undo.End();                                 // right after the last change
_undo.Undo(out int kept);                    // the last action, then the one before
```

- `Undo` loads the regions it needs. When one cannot be read right now, it returns false and changes nothing; try again later.
- A column whose land changed after the action stays as it is, and so does one in a damaged region. `kept` counts them. Use one `LandUndo` for each player.
- With several players, `Undo((x, z) => MayChange(x, z), out kept)` also leaves columns alone that the game wants to keep, for example those under a building of somebody else.
- It restores the land and the fluid in it, not blocks and objects. What else belongs to the action goes back with it through `undo.Also(x, z, () => RemoveBuilding(id))`.
- `End` returns false when the action was too large to be kept. Tell the player that it cannot be undone. Nothing is saved, and the oldest actions go when the memory limit is reached.

**Data for a region.** A map that belongs to the land, such as soil quality, goes into an `IRegionData` in `GameWorldOptions.RegionData`. It is saved and loaded with the region. Call `Hosted.MarkRegionChanged` after a change. `IRegionData.Attach` hands over the world when it opens, and `Unload` tells that a region goes. [06](06-persistence.md#save-behaviour) has the rules.

**Fluids of your own.** Set `GameWorldOptions.FluidRule` to move fluids in another way than `FluidSimulator`, for example as real volumes: `FluidRule = context => new MyWater(context)`. `GameWorldOptions.FluidBudget` limits the cells per step, for the rule of the engine as well. See [Fluids](03-world.md#fluids) for what the rule must do. `Hosted.FluidRule` is the rule, and `Hosted.FluidSimulator` throws when it is not the one of the engine.

**Buildings and other large objects.** Add their boxes to `Hosted.Solids`. Bodies then collide with them, `TryBuild` keeps their cells free, and `Pick` returns the nearer of land and objects; `Raycast` sees land only. The set is not saved, so keep each building as an entity with a `PersistentId`. `EntitySolids` keeps the boxes of all entities with a component and follows the regions:

```csharp
var solids = new EntitySolids<Building>(world.Hosted, (Entity e, in Building b, List<Aabb> boxes) => AddBoxes(b, boxes));
solids.Update(entity);                                   // after each spawn, change and destroy
if (solids.TryGetEntity(pick.Solid.Id, out Entity hit))  // the building that the player points at
```

Before the game checks a place for a building, `Hosted.EnsureAreaLoaded` loads the regions that it touches and tells whether one is damaged.

Create it before the first area is loaded. `SolidSet.Turn` turns the boxes of a model. A building that reaches into another region is there only while its own region is loaded. [03](03-world.md#solid-objects) tells what happens to a body where an object is added.

**Saving.** `Step` starts a save every `GameWorldOptions.AutosaveSeconds` of steps, 60 by default. It is written beside the steps. `LastSave` tells the outcome. 0 turns it off. `StepsSinceSave` counts the steps since a save started, for a game that saves at moments of its own. `Save` writes everything and waits. It never throws for storage errors; check `Ok`. Call it when the game pauses, in `OnSuspend`, and in `OnExit`, where a failure goes to `Fail`, so the process returns 1. On Android `OnSuspend` has about 4 seconds. `GameWorld.Dispose` saves again if needed and logs a failure.

**Saving players.** Handle `GameWorld.Saving` and pass each player record to `Hosted.StagePlayerRecord`. The event comes before every save and before changed regions leave memory, so players and world are stored together. Do nothing else in it: loading an area, `Step` and `Save` throw there. Subscribe after the stored record was read. A game that writes records only in its own save method stores the world without the player in an autosave.

**Errors.** An exception from any callback is logged and `Run` returns 1. `OnExit` is skipped, but owned objects are still disposed in reverse order, so the world is still saved. Then GameApp releases the HUD, the renderer and the window.

**Threads.** Workers run terrain generation, light and mesh building. Generators, light delegates and `BlockLooks` delegates must be pure. Everything else is main-thread only.

The numbered rules below keep game rules independent of the host.

### Commands
1. `Player.Step` uses `input.Yaw` only for the walk direction and never writes `Player.Yaw`. Otherwise a 20 TPS step would pull the camera back to an older yaw.
2. Non-finite numbers in `MoveInput` read as 0. Axes are clamped to -1..1, and `speed` to 0..`MaxSpeed`.
3. A client never sends a speed. It sends a run flag in its own command struct, and the rules choose the speed.
4. `Submit` uses the current tick number, so a command runs in the next step. An unregistered type throws.
5. An `IntentValidator` sees no player. Reach, ownership and claims are checked in the rule, using `AcceptedSources`.
6. `player` is a small number from the game's own map. Do not use `Entity.Index` alone, because indices are reused.
7. When the window loses focus, every `InputAction` reads as released. `OnStep` keeps running.

### Rules and hosting

8. Game rules are `ISystem`s in a project that references `RedStrata.Gameplay`, never `App` or `View`. One shared method registers them in both hosts:
```csharp
static void AddRules(GameWorld world)
{
    world.Hosted.Simulation.Intents.Register<Dig>();
    world.Hosted.Simulation.Scheduler.Add(new DigRule(world));
}
// Local game:   AddRules(GameWorld.Open(...));
// Server:       in IGameModule.Register: AddRules(GameWorld.Attach(ctx.World));
//               ctx.OnIntent(1, (player, bytes) => decode with ByteReader, validate, then world.Submit(dig, number));
```
9. On an attached world, `Step`, `Save` and `Jobs` throw, and `Dispose` leaves the host alone. `Attach` does not read the world, because `Register` runs before `CompleteIdentity`. It does not enable the terrain cache.
10. A view must never draw a world that another thread ticks. A LAN host draws its own replicated `VoxelWorld`.

### World

11. Unloaded columns are walls. A body already standing in one holds still.
12. `TryDig` and `TryBuild` are for whole-block terrain. A game with partial heights writes its own terrain rules.
13. `FindSpawn` takes the feet height from collision box tops and the slope of smooth land, those of solid objects included, not from `Solid`, because a partial top cell reports as solid.

## Playing on a server

`RemoteWorld` in `RedStrata.Client` is the counterpart of `GameWorld` for a world that a `GameServer` runs. It knows neither `App` nor `View`, so a bot can use it too.

```csharp
var world = RemoteWorld.Connect(new RemoteWorldOptions(address, "Ann", trust, layout, materials,
    seed => GenerationGraph.Create(new MyGenerator(), seed, layout, materials), codecs)
{
    PoseOf = (entities, e) => entities.TryGet(e, out Walker w) ? new Pose(w.Position, w.Yaw) : null,
});
PredictedBody<Walker, WalkInput>? me = null;

// in each frame
world.Update();
if (world.State == RemoteState.Closed) ShowError(TextFor(world.CloseCode, world.Rejected)); // CloseReason is English, for the log
if (world.State == RemoteState.Playing)
{
    me ??= new PredictedBody<Walker, WalkInput>(world, new WalkRules(() => world.Collision));
    for (int due = world.StepsDue(); due > 0; due--) me.Step(ReadInput());
    camera.Position = me.DrawPosition + eyes;
}
```

- `Connect` returns at once. In a `GameApp`, wait for `Playing` in `OnLoading`. `Voxels`, `Columns`, `Jobs` and `Collision` exist from `Loading` on, because the seed comes from the server. `Playing` begins when the chunk of the player and its eight neighbours arrived; the server must stream at least one chunk around a player. Give `Columns` to a `WorldView`, and dispose the view before the world.
- An Android app needs `<uses-permission android:name="android.permission.INTERNET" />` in its manifest, as in `android/Terraces.Android`.
- `IPrediction<TState, TInput>` in `RedStrata.Entities` holds the movement rules of the game, so a project for the rules needs no client module. The server uses the same `Read` and `Step` in `GameServerContext.OnInput` and passes `ctx.World.Simulation.Clock.TickSeconds` as the time. `TState` must hold all that a step reads and changes, and all of it must be replicated without loss, else the client corrects itself all the time.
- An input holds what the player keeps pressed. It may be repeated, or be left out after a pause, so a single event such as a click is an intent: `RemoteWorld.Send`. It returns false when too many wait already; then try again in the next frame.
- To let players in by a key, a token or a password instead of the name, set `RemoteWorldOptions.Login` on the client and `ctx.AdmitPlayer` on the server ([05](05-networking.md#joining)):

```csharp
Login = binding => key.SignData(binding.Span, HashAlgorithmName.SHA256),            // client
ctx.AdmitPlayer = join => TryFindPlayer(join.Login, join.Binding, out ulong id)     // server
    ? JoinDecision.Accept(id) : JoinDecision.Refuse(MyReasons.UnknownKey);
```

- The server answers with `ctx.Send(player, type, bytes)`, and the client gets it from `RemoteWorld.MessageArrived`. Add that handler right after `Connect`, and send the first messages in `ctx.PlayerJoined`. It returns false when too much is on the way.
- `JoinDecision.Wait(task)` answers a login later, `JoinDecision.Accept(id, replace: true)` lets a player take over from an old connection, and `ctx.Kick(player, reason)` removes one.
- `ctx.PauseWorld` lets the world stand while the server goes on, for example `ctx.PauseWorld = () => ctx.PlayerCount == 0;`. The simulation clock stands too. `HostedWorld.TickPaused` does the same for a host of its own.
- `ctx.Post(action)` runs an action between two steps and may be called from any thread, for example that of a console. `ctx.RequestSave()` saves beside the ticks without waiting for the autosave.
- An empty input means that the player stands. The handler still makes the step, for example so that the player falls.
- Make exactly the steps that `StepsDue` says, and not those of an own timer. It follows the clock of the server.
- Rules read `State`. Draw at `DrawPosition`: it lies between the last two steps, and a correction glides in within 0.1 s. More than 2 m is a teleport and shown at once.
- Other entities: `TryGetPose`, 0.1 s behind the newest snapshot (`InterpolationSeconds`), at least three ticks. What moves faster than 100 m/s was teleported and is not shown in between.
- Chunks that did not arrive are walls. `Raycast` and `Pick` miss them. Solid objects that are not cells, such as mirrored buildings, go into `RemoteWorld.Solids`. `EntitySolids` keeps them up to date: `world.SnapshotArrived += new EntitySolids<Building>(world.Entities, world.Solids, AddBoxes).Refresh;`
- On the server, `ctx.ReplicateAll<Building>()` in `Register` sends every entity with that component to the clients, also those made later or loaded with a region. `ctx.Replicate(entity)` does it for one; ids are not saved, so call it again for an entity that came with a region. All its components together have to fit one datagram, about 1 KB. `ctx.PlayerLeft` tells that a player goes, while the entity is still there.
- Everything belongs to the thread that calls `Update`. `Entities` is written anew by each snapshot, so only read it. After `Closed` the world stays readable until `Dispose`.

## Rendering

A game draws in `OnDraw` with `Renderer` (the `VoxelRenderer`), `Hud` and the renderers that it makes from `Gl`. Give each of them to `Own`. The XML comments have the details.

### Camera

`Camera(eye, yaw, pitch, fovY, width, height)` is one frame of the viewer. Yaw 0 looks along +Z, PI/2 along +X. A positive pitch looks up.

- `Near` and `Far` are the clip distances in metres. 0 means 0.05 and 512.
- `OrthoHeight` above 0 makes a parallel view that shows this many metres from the lower to the upper edge. `fovY` is not used then.
- `FocusDistance` is the distance from the eye to the point looked at. A parallel view has fog only with it, measured level from that point. A perspective view measures fog from the eye; `RenderEnvironment with { FogFromFocus = true }` measures it from the focus too, for a camera that orbits a point. `FogStart` and `FogEnd` then do not depend on the zoom.
- `ScreenRay` gives the line of sight through a pixel, for picking. `Pointer.Ray` does it for the pointer.

### Order of a frame

```csharp
Renderer.BeginFrame(camera, environment);                   // clears colour and depth
_sky.Draw(camera, environment, sunAngle, atlas, sunLayer, moonLayer);
using (FarPass far = FarPass.Begin(Gl, camera, 6000))       // optional
{
    _surfaces.Begin(far.Camera, environment);
    _surfaces.Draw(_landMaterial, _farMeshes);
}
_meshes.Begin(camera, environment);
_meshes.Draw(_tree, _bark, _treeInstances);
Renderer.Render(camera, environment, clear: false);         // land and water
_lines.Draw(camera, _ends, 0x202020);                       // optional
// block outline, then HUD
```

Draw opaque things before `Render`: it ends with the translucent cubes, which do not write depth, so anything drawn later is not seen through water correctly. Draw the transparent materials of the game after `Render`; those of the far range come last in their `FarPass`.

### Materials

A `SurfaceMaterial` is used by `VoxelRenderer.SurfaceMaterial` (the smooth land), `SurfaceRenderer` and `MeshRenderer`.

| Factory | Look |
| --- | --- |
| `Textured(gl, atlas)` | The layer of the surface, one repeat per metre. The default of the voxel renderer |
| `Triplanar(gl, atlas, metresPerTile)` | Three projections, so steep slopes are not stretched |
| `Model(gl, texture, alphaCutoff, doubleSided)` | A cooked model |
| `new SurfaceMaterial(gl, name, glsl, textures)` | GLSL of the game |
| `SurfaceMaterial.Transparent(gl, name, glsl, textures)` | The same, blended by `o.alpha`: water, glass, previews. Not for `VoxelRenderer.SurfaceMaterial`. The things of one `Draw` are sorted by distance, several calls are not |

The GLSL is the same for both OpenGL profiles and has no `#version` line. It defines one function and may declare functions and uniforms (float, vec2, vec3, vec4, int, bool). `Set` gives a uniform its value. Textures are `uTex0`, `uTex1` and so on, all `sampler2DArray`, at most 8. Names that start with `rs` belong to the engine.

```glsl
uniform float wet;
void surface(in SurfaceIn s, inout SurfaceOut o) {
    vec4 t = textureGrad(uTex0, vec3(s.uv, float(s.layer)), s.uvDx, s.uvDy);
    o.color = t.rgb * s.tint * (1.0 - 0.4 * wet);
}
```

| `SurfaceIn` | Value |
| --- | --- |
| `vec3 position` | World position in metres, modulo 1024. Patterns in it must repeat in 1024 m |
| `vec3 local` | Metres from a point on a whole metre near the surface. More exact than `position` |
| `vec3 normal` | World normal, length 1 |
| `vec2 uv`, `uvDx`, `uvDy` | Land: one unit per metre along the main axis of the normal. Mesh: the uv of the vertex. The other two are the changes to the next pixel |
| `uint layer`, `second`; `float blend` | Layers of the land and how much of the second one to mix in. 0 for a mesh. Layer 65535 is a cell without a look |
| `vec3 tint` | Tint of the palette. Mesh: vertex colour times the tint of the instance |
| `vec2 light` | Sky and block light, 0 to 1 |
| `float occlusion` | 1 is open. Always 1 for a mesh |
| `bool farLand` | True while a `FarPass` is open, so for all of `FarTerrain` |

| `SurfaceOut` | Meaning |
| --- | --- |
| `vec3 color` | Colour before light and fog. Starts as the tint |
| `vec3 normal` | A changed normal changes the face shade |
| `float emissive` | 0 is lit by the world, 1 is shown as it is |
| `float alpha` | Below 0.5 the pixel is not drawn. Starts as 1, on a mesh as the vertex alpha |

**World positions.** `s.position` starts again every 1024 m. Give a point of the world with `SetPosition(name, Double3)`, which reduces it the same way into a `vec3` uniform, and take the way from it to the pixel with `rsDelta`, the short way round, -512 to 512 m for each axis:

```glsl
uniform vec3 lamp;   // material.SetPosition("lamp", lampPosition);
void surface(in SurfaceIn s, inout SurfaceOut o) {
    o.emissive = 1.0 - smoothstep(2.0, 3.0, length(rsDelta(s.position, lamp)));
}
```

**Far land.** One material can draw near and far land. Leave out what would come again every 1024 m, such as a brush or a map of roads, where `s.farLand` is true.

**Maps of the game.** `GlTextureArray.CreateSingleChannel(gl, width, height, layers)` has one byte for each texel, a quarter of the memory of the RGBA arrays. A shader reads it as `.r`, 0 to 1. `UploadRect(layer, x, y, width, height, texels)` sends a small change, with the rows of the rectangle one after the other; it works for RGBA arrays too (4 bytes a texel). The rectangle must lie inside the layer. It writes mip 0 only, and texels around it in a layer that was never uploaded become 0.

```csharp
_roads = Own(GlTextureArray.CreateSingleChannel(Gl, 128, 128, 64));
_roads.UploadRect(layer, x, z, 1, 1, [255]);        // one column became a road
```

```glsl
bool road = !s.farLand && texelFetch(uTex1, ivec3(column & 127, layer), 0).r > 0.5;
```

Nothing is blended. An error in the GLSL throws at creation and names the material and the line.

**Cost of the alpha test.** Dropping pixels needs `discard`. A program with `discard` loses early depth writes and, on phones, much of the removal of hidden pixels, for all that it draws. A material made with the constructor has the test. Pass `opaque: true` if it never drops a pixel; it then ignores `alpha`:

```csharp
var ground = new SurfaceMaterial(Gl, "ground", glsl, opaque: true, atlas);
```

`Textured`, `Triplanar` and `Model` with cutoff 0 are opaque, also on meshes with vertex alpha. Use `Model` with a cutoff above 0 for leaves, fences and the like.

**Compile time.** The constructor compiles for sections and static meshes, the factories for the one use that they are made for. Other programs are compiled at first use. Call `SurfaceRenderer.Prepare` and `MeshRenderer.Prepare` while loading to compile what those two need.

### Models

`GpuModel` (in `RedStrata.App`) puts a cooked model on the graphics card: the mesh, its texture and the materials of its submeshes. From `house.glb` to a building that bodies collide with:

```csharp
// OnLoad. models/house.glb is cooked into the pack; its "solid:" nodes are not drawn but become Solids.
MeshAsset asset = pack.LoadMesh("models/house.glb");
_meshes = Own(new MeshRenderer(Gl));
_house = Own(new GpuModel(Gl, asset, _meshes));
_houseSolids = asset.Solids.ToArray();          // the game keeps the boxes, GpuModel does not

// Build one. turns is 0 to 3; the boxes turn with the model.
var boxes = new Aabb[_houseSolids.Length];
SolidSet.Turn(_houseSolids, turns, position, boxes);
world.Hosted.Solids.Add(boxes, tag: 1);         // at least one box: a model without "solid:" nodes has none
_houses.Add(new MeshInstance(position, turns * (Math.PI / 2)));

// OnDraw
_meshes.Begin(camera, environment);
_house.Draw(_meshes, CollectionsMarshal.AsSpan(_houses));
```

- `Draw` draws every submesh and returns the number of instances in view. A `MeshInstance` is position, yaw, scale, tint and light; use its constructor, because a default value has scale 0.
- `Draw(renderer, material, instances)` draws the whole model with a material of the game, such as a ghost of a building. Such a material can use `GpuModel.Texture`.
- `Material(index)` and `Material(name)` give the material of a submesh, by its place or its name in the source file. Submeshes with the same texture use, alpha cutoff and sides share one object, so a change to it shows on all of them.
- Disposing the model frees its GL objects, not the materials of the game. After a lost context they are rebuilt with the rest.

Without `GpuModel`, make one `StaticMesh`, a `GlTextureArray` of `MeshAsset.BaseColorTexture` and a `SurfaceMaterial.Model` for each submesh, and call `MeshRenderer.Draw(mesh, material, instances, part.FirstIndex, part.IndexCount)` for each.

### Lines

`LineRenderer.Draw(camera, ends, color, pull)` draws one segment for each pair of `Double3` points, at most 65536: the outline of a brush, a selection box or a line for debugging. The colour is 0xRRGGBB. Lines are one pixel wide, without light and fog, and are hidden behind what was drawn before, so draw them after the land. They are moved `pull` metres (0.02) towards the eye, so that a line on a surface is seen; their place on the screen stays. A segment is straight: over uneven land, give a point at each step, or use `DrawOutline` for the edge of a rectangle of columns.

```csharp
// Field, so that nothing is allocated each frame: Func<int, int, double?>
_ground = (x, z) => world.Voxels.TryGetSurface(x, z, out Fixed top, out _) ? top.Metres : null;

_lines.DrawOutline(camera, brush.X, brush.Z, brush.Size, brush.Size, _ground, 0xFFFFFF);
_lines.DrawOutline(camera, plan.X, plan.Z, plan.Width, plan.Depth, plan.Level.Metres, 0x80FF90); // one height
```

It draws a line along the outer side of each column of the edge, at the height of the column, and one up or down where the next column of that side differs. Null leaves a column out. A side has 1 to 1024 columns.

### Far land

Land beyond the loaded area is drawn as `GpuSurfaceMesh` objects with a `SurfaceRenderer`. The vertices are those of the surface lists; `SetData(origin, scale, vertices)` places them, with a scale from 1/256 to 256. `FarPass` draws them behind the near land.

- Perspective view: the pass has its own depth range, from `near` (16 m) to `far`, and clears the depth at its end. The near land is therefore painted over far land even where the far land stands in front of it. That shows only when the eye is outside the loaded near land and far land rises between.
- Parallel view: both passes use `Near` and `Far` of the camera, so set `Camera.Far` to the end of the far land. Hills hide what is behind them. Where both have the same ground, the near land wins.
- The far land must start closer than the near land ends, or the sky shows between them.

`FarTerrain` does all of this for the land of the generator, up to 16 km away. How it works is in [07](07-client.md#far-land).

```csharp
// While loading: it compiles a shader. The material may be null with BlockLooks.FromColors.
_far = Own(new FarTerrain(Gl, view, generator, landMaterial, new FarTerrainOptions { Radius = 4096 }));

// Each frame, in this order
view.Update(eye);
_far.Update(eye);

// Drawing
Renderer.BeginFrame(camera, environment);
_sky.Draw(camera, environment, sunAngle, atlas, sunLayer, moonLayer);
_far.Draw(camera, environment);                             // a FarPass of its own
Renderer.Render(camera, environment, clear: false);
```

The game sets:

- **Fog.** Both lands have the fog of the same environment. Set `FogEnd` to about `Radius` and `FogStart` to about half of it. With the fog of the near land the far land is not seen.
- **`Camera.Far` in a parallel view.** Set it to `_far.FarDistance(camera.Eye)`, or the land ends at 512 m. A perspective view does not need it.
- **Edits.** Beyond the near land they show only if the field knows them. Give `FarTerrain` an `IBaseField` that adds them, for example an open pit, and call `Invalidate(x, z)` for a changed column. It only marks the tiles. Workers call the field while the game runs, so its edits must be safe to read from other threads.

Draw your own far meshes with the same `FarPass` as above, before or after `_far.Draw`, but not both kinds in one pass: in a perspective view each pass clears the depth, so the later one covers the earlier one.

`FarTerrainOptions.Detail` above 1.25 gives finer land and more tiles. `UpdateMs` and `UploadBytes` limit the work per update. Only a hole in the land goes beyond them, for example after a jump. Keep `WorldViewOptions.UnloadMargin` at 1 or more, or each chunk that the viewer passes makes such holes. Until the near land is loaded, the far land is in its place, but a perspective view draws nothing of it within 16 m of the eye.

## Terrain cache and worker meshing

`GameWorld` and `WorldView` do this for you. It matters only when you use `VoxelWorld` directly.

Without a cache, every `VoxelWorld.Cell` read evaluates the generator on the calling thread. A game moves this to `JobScheduler` workers:

```csharp
var cache = world.EnableTerrainCache(jobs, maxColumns: 2048);  // throws if called twice; world.Terrain returns it
cache.Request(cx, cz);                 // nearest first
cache.Release(cx, cz);                 // cancels a queued job
bool ok = cache.IsAreaReady(cx, cz);   // 3x3 columns, needed before lighting or meshing a section
cache.Pump(64);                        // every frame, on the owner thread
```

- `Pump` must run every frame. Finished columns reach the owner thread only through it, and released jobs count toward `Capacity` until it consumes them.
- Reads use ready columns, overlay edits still win, unready columns fall back to the generator. Output is identical either way.
- Failed columns back off for 60 pumps before they are queued again (`Failures`, `PendingCancelled`, `InFlight`, `ReadyCount` report state).
- `VoxelWorld` is not disposable. Dispose the cache before the `JobScheduler`. `JobScheduler.Dispose` drops queued jobs and waits up to 2 s per worker. The handle of a dropped job never completes. The exception is a wait without timeout from a worker thread or a job body, which runs that job.

Meshing is split in two. On the owner thread, `SectionMesher.Gather(cx, sy, cz, input)` fills a `SectionInput` (18^3 snapshot). On a worker, `BuildFromInput(input, buffer)` builds the mesh using a `new SectionMesher(WorldLayout)` of its own. `Build` does both and yields the same bytes. `WorldView` does this for a game.

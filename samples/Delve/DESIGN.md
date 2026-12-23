# Strata Delve — full game design (v2)

Singleplayer survival on RedStrata. Builders: read only the sections you are pointed at.

## 1. Engine changes

### 1.1 Voxel vertex v2 — 8 bytes (`src/RedStrata.Meshing`)
| Off | Field |
|---|---|
| 0,1,2 | u8 x, y, z (0..16 section-local) |
| 3 | bits 0-2 normal (0 +X,1 −X,2 +Y,3 −Y,4 +Z,5 −Z, 6 cross plane x=z, 7 cross plane x=16−z); bits 3-4 AO 0..3; bit 5 alpha-cutout; bit 7 emissive |
| 4-5 | u16 LE texture-array layer |
| 6 | light: low nibble sky 0..15, high nibble block 0..15 |
| 7 | tint index 0..15 (0 = white; uniform palette of 16), upper bits 0 |

UV derives from section-local position + normal in the shader (REPEAT wrap) so greedy quads tile. Merging also needs equal per-corner light. Corner light = average over the up to 4 non-opaque cells in front of the face around that corner, sky and block separately. Meshes are not persisted.

```csharp
public enum VoxelRenderMode : byte { Invisible = 0, Opaque = 1, Translucent = 2, Cutout = 3, Cross = 4 }
public readonly record struct VoxelAppearance(VoxelRenderMode Mode, ushort TopLayer, ushort SideLayer, ushort BottomLayer, bool Emissive = false, byte Tint = 0)
{ public static VoxelAppearance Invisible => default; }
public delegate VoxelAppearance AppearanceResolver(in CellInfo cell);
public SectionMesher(IVoxelQuery world, WorldLayout layout, AppearanceResolver appearance, IVoxelLightQuery? light = null); // null = sky 15 everywhere
// src/RedStrata.World/Voxels/IVoxelLightQuery.cs
public interface IVoxelLightQuery { byte LightAt(Int3 cell); } // sky | block<<4; above MaxY → 0x0F, below MinY → 0
```

### 1.2 Lighting — new `src/RedStrata.Lighting` (Core, World)
```csharp
public readonly record struct LightProps(byte Emission, byte Opacity); // 0..15; Opacity 15 blocks all
public delegate LightProps LightPropsResolver(in CellInfo cell);
public sealed record LightSettings(int MaxColumns = 2048, int QueueCapacity = 1 << 18);
public sealed class VoxelLightField : IVoxelLightQuery
{
    public VoxelLightField(IVoxelQuery world, WorldLayout layout, LightPropsResolver props, LightSettings settings);
    public byte LightAt(Int3 cell);
    public int SkyLight(Int3 cell); public int BlockLight(Int3 cell);
    public void RequestColumn(int cx, int cz); public void ReleaseColumn(int cx, int cz);
    public bool IsColumnLit(int cx, int cz);   // initial solve done
    public bool IsAreaLit(int cx, int cz);     // 3x3 lit; mesher gate
    public void OnCellChanged(Int3 cell);      // queue incremental add/remove BFS
    public int Process(int maxCellVisits);     // main thread, budgeted
    public int DrainDirtySections(List<Int3> output); // (cx, sy, cz) to remesh, no allocation
    public void Clear();
}
```
Storage `LongMap<ColumnLight>`, sections of 4096 bytes allocated lazily (null = uniform). Not persisted. Sky: 15 straight down until opacity > 0, then BFS; block light BFS from emitters; removal = two-queue unlight. Preallocated int ring queues; overflow marks the column for full re-solve. Owner: game thread. A game that uses `ColumnStreamer` gets column light solved on workers ([09](../../docs/09-game-api.md)), so its light delegates must be pure.

### 1.3 Audio
`src/RedStrata.Platform/IAudioOutput.cs`:
```csharp
public readonly record struct AudioFormat(int SampleRate, int Channels); // 44100, 2
public interface IAudioRenderCallback { void Render(Span<short> interleaved); } // audio thread
public interface IAudioOutput : IDisposable { AudioFormat Format { get; } bool IsRunning { get; } void Start(IAudioRenderCallback callback); void Stop(); }
public sealed class NullAudioOutput : IAudioOutput { } // headless/tests/fallback
```
`src/RedStrata.Platform.Win32/Audio/WinMmAudioOutput.cs` + `Native/WinMm.cs`: LibraryImport winmm (waveOutOpen/PrepareHeader/Write/UnprepareHeader/Reset/Close) + kernel32 events; CALLBACK_EVENT, 4×1024-frame 16-bit stereo buffers in NativeMemory, one refill thread. `public static bool TryCreate(AudioFormat format, out WinMmAudioOutput? output)`; no device → false.

New `src/RedStrata.Audio` (Core, Platform):
```csharp
public enum AudioBus : byte { Master, Music, Sfx, Ui, Ambience, Count }
public sealed class AudioClip { public AudioClip(short[] samples, int channels, int sampleRate); public int Channels { get; } public int SampleRate { get; } public int FrameCount { get; } }
public readonly record struct PlayParams(float Volume, float Pitch, float Pan, AudioBus Bus, bool Loop);
public sealed class AudioMixer : IAudioRenderCallback
{
    public AudioMixer(AudioFormat format, int maxVoices = 32, int commandCapacity = 256);
    public int Play(AudioClip clip, in PlayParams p); // game thread; voice handle or -1
    public void Stop(int voice); public void SetBusVolume(AudioBus bus, float volume);
    public void Render(Span<short> interleaved);      // audio thread
}
public static class AudioSpatial { public static void Attenuate(Double3 listener, double listenerYaw, Double3 source, double maxDistance, out float volume, out float pan); }
```
Lock-free SPSC command ring (fixed array, Volatile indices), fixed voices, linear resampling, float accumulate buffer then clamp.

### 1.4 GL (`src/RedStrata.Render.GL`)
- GlApi: `TexImage3D`, `TexSubImage3D`, `GenerateMipmap`, `Uniform3fv`, `Uniform2f`.
- `public sealed class GlTextureArray : IDisposable { GlTextureArray(GlApi gl, int width, int height, int layers, int mipCount); void Upload(int layer, int mip, ReadOnlySpan<byte> rgba); void GenerateMips(); int Layers; uint Handle; }` — NEAREST mag, NEAREST_MIPMAP_LINEAR min. No Assets dependency.
- `RenderEnvironment(float SkyR, float SkyG, float SkyB, float FogStart, float FogEnd, float Daylight, float BlockR = 1f, float BlockG = 0.85f, float BlockB = 0.6f, float MinLight = 0.04f, float Time = 0f)`.
- VoxelRenderer: `SetTextures(GlTextureArray)`, `SetTintPalette(ReadOnlySpan<float> rgb16)`; shader v2 samples `sampler2DArray`, discard on cutout alpha, `light = max(sky/15*Daylight, block/15*BlockRGB)` with gamma curve, `max(MinLight)`, × AO × face shade; emissive ignores light. `DrawBlockOverlay(in Camera cam, int x, int y, int z, int layer, float alpha)` (crack). Keep `DrawBlockOutline`.
- Entities:
```csharp
public readonly record struct CuboidFaceLayers(ushort PosX, ushort NegX, ushort PosY, ushort NegY, ushort PosZ, ushort NegZ);
public readonly record struct CuboidPart(float SizeX, float SizeY, float SizeZ, float PivotX, float PivotY, float PivotZ, float OffsetX, float OffsetY, float OffsetZ, CuboidFaceLayers Faces, int Parent);
public sealed class CuboidModel { public CuboidModel(CuboidPart[] parts); public int PartCount { get; } }
public readonly record struct CuboidPose(double X, double Y, double Z, double Yaw, float Scale, float Light, float Flash);
public sealed class EntityRenderer : IDisposable
{ public EntityRenderer(GlApi gl, int maxQuads = 16384);
  public void Begin(in Camera cam, in RenderEnvironment env, GlTextureArray atlas);
  public void Draw(CuboidModel model, in CuboidPose pose, ReadOnlySpan<float> partPitch);
  public void End(); }
public sealed class SkyRenderer : IDisposable { public SkyRenderer(GlApi gl); public void Draw(in Camera cam, in RenderEnvironment env, double sunAngle01, GlTextureArray atlas, ushort sunLayer, ushort moonLayer); }
```
- HUD: `HudVertices.FloatsPerVertex` 8 → 9 (x,y,u,v,r,g,b,a,layer; layer −1 = font atlas), one batch. `HudRenderer.SetSprites(GlTextureArray)`, `DrawSprite(int layer, float x, float y, float w, float h, float r, float g, float b, float a)`, `DrawNineSlice(int layer, float x, float y, float w, float h, float border, float r, float g, float b, float a)`.

### 1.5 Window input
`IGameWindow` gains `(double X, double Y) MousePosition { get; }` (client px, top-left) and `int ReadTypedChars(Span<char> output)` (WM_CHAR this frame, ≤32). `Key` gains before `Count`: `Delete, Minus, Equals, F6, F7, F8, F9, F10, F12`.

## 2. Delve.Game

### 2.1 Shared contracts (Phase 1)
`Content/DelveIds.cs`:
```csharp
public readonly record struct ItemId(ushort Value) { public static readonly ItemId None = default; public bool IsNone => Value == 0; }
public enum BlockKind : byte { Air, Grass, Dirt, Sand, Gravel, Sandstone, Limestone, Slate, Basalt, Bedrock, CoalOre, CopperOre, IronOre, EmberOre,
  Log, Leaves, Planks, Cobble, Workbench, Furnace, Torch, BerryBush, RedMushroom, GlowMushroom, Water, Lava, Glass, EmberHeart, Count }
public enum ToolKind : byte { None, Pickaxe, Axe, Shovel, Sword }
public enum ToolTier : byte { Hand = 0, Wood = 1, Stone = 2, Copper = 3, Iron = 4, Ember = 5 }
public enum ItemKind : byte { Block, Tool, Food, Material, Fuel }
public enum MobKind : byte { Hare, Grazer, Crawler, Gloom, EmberImp, Count }
public enum CraftStation : byte { Hand, Workbench, Furnace }
public enum BlockShape : byte { Cube, Cutout, Cross, Fluid, None }
public enum GamePhase : byte { Playing, Dead, Won }
public enum GameSound : byte { None, DigStone, DigDirt, DigWood, DigLeaves, BreakStone, BreakDirt, BreakWood, Place, StepStone, StepGrass,
  Hurt, Death, Eat, Pickup, Craft, FurnaceLit, Swing, Hit, MobGrowl, MobHurt, MobDeath, CritterChirp, Splash, LavaBubble, Click, Win, Count }
public enum GameEventKind : byte { Sound, Toast, PlayerHurt, PlayerDied, Respawned, Won, ItemPicked, Crafted, StationOpened }
```
`Content/DelveDefs.cs`:
```csharp
public readonly record struct BlockTextures(string Top, string Side, string Bottom);
public sealed record BlockDef(BlockKind Kind, string Key, string Name, double Hardness /* <0 unbreakable */, ToolKind Tool, ToolTier RequiredTier,
  ItemId Drop, int DropMin, int DropMax, BlockTextures Textures, BlockShape Shape, byte LightEmission, byte LightOpacity, MaterialFlags Flags, GameSound DigSound, GameSound BreakSound);
public sealed record ItemDef(ItemId Id, string Key, string Name, ItemKind Kind, int MaxStack, string Icon, BlockKind Places,
  ToolKind Tool, ToolTier Tier, int Durability, double MiningSpeed, int AttackDamage, int Food, double Saturation, int FuelTicks);
public readonly record struct RecipeInput(ItemId Item, int Count);
public sealed record Recipe(int Id, ItemId Output, int OutputCount, RecipeInput[] Inputs, CraftStation Station);
public readonly record struct SmeltRecipe(ItemId Input, ItemId Output, int Ticks);
public sealed record MobDef(MobKind Kind, string Name, bool Hostile, int MaxHealth, int AttackDamage, double Speed, double HalfWidth, double Height,
  double SightRange, int MinDepthY, int MaxDepthY, ItemId Drop, int DropMin, int DropMax, GameSound Ambient);
```
`Content/DelveContent.cs`:
```csharp
public sealed class DelveContent
{
    public static DelveContent Create(); // validates tables; throws on bad data
    public BlockDef Block(BlockKind kind); public ItemDef Item(ItemId id); public bool TryItem(string key, out ItemId id);
    public ReadOnlySpan<BlockDef> Blocks { get; } public ReadOnlySpan<ItemDef> Items { get; }
    public ItemId BlockItem(BlockKind kind); // None if not placeable
    public ItemId Tool(ToolKind kind, ToolTier tier);
}
public static class DelveItems { /* const ushort ids, APPEND-ONLY: Stick, Coal, RawCopper, RawIron, CopperIngot, IronIngot, EmberCrystal, Berries,
  Mushroom, RoastMushroom, RawMeat, CookedMeat, Torch, one per placeable block, 20 tools (Pickaxe/Axe/Shovel/Sword × Wood..Ember) */ }
```
`Rules/Inventory.cs`:
```csharp
public readonly record struct ItemStack(ItemId Item, int Count, int Durability) { public bool IsEmpty => Count <= 0 || Item.IsNone; }
public sealed class Inventory
{ public const int HotbarSize = 9, BackpackSize = 27, Size = 36;
  public Inventory(DelveContent content);
  public ItemStack this[int slot] { get; } public void Set(int slot, ItemStack s);
  public int Add(ItemId item, int count, int durability = -1); // leftover
  public int CountOf(ItemId item); public bool TryRemove(ItemId item, int count);
  public void Click(int slot, ref ItemStack cursor, bool split);
  public bool DamageTool(int slot, int amount); // true if broke
  public void Clear(); }
```
`Rules/GameEventQueue.cs`:
```csharp
public readonly record struct GameEvent(GameEventKind Kind, GameSound Sound, Double3 Position, int A, int B, string? Text);
public sealed class GameEventQueue { public GameEventQueue(int capacity = 256); public void Push(in GameEvent e); public bool TryPop(out GameEvent e); public int Count { get; } }
```
Text is always a cached constant. Full ring drops the oldest.

`DelveTypes.cs` (append with defaults):
```csharp
public readonly record struct PlayerInput(double Yaw, double Pitch, bool Forward, bool Back, bool Left, bool Right, bool Jump, bool Sprint, bool Attack = false, bool Use = false, bool Sneak = false, double MoveX = 0, double MoveY = 0); // stick right/ahead, replaces the keys unless both are 0
public readonly record struct PlayerView(/* existing */ ..., double Health = 0, double MaxHealth = 20, double Hunger = 0, double MaxHunger = 20,
  double Air = 10, bool HeadInWater = false, bool InLava = false, GamePhase Phase = GamePhase.Playing, double DigProgress = 0, double HurtFlash = 0);
public readonly record struct MobView(int Id, MobKind Kind, Double3 Feet, double Yaw, double WalkPhase, double HurtFlash, byte Light);
public readonly record struct DropView(int Id, ItemId Item, Double3 Position, double Spin, byte Light);
public readonly record struct FurnaceView(Int3 Cell, ItemStack Input, ItemStack Fuel, ItemStack Output, double Burn01, double Progress01);
public readonly record struct GameClock(long Tick) { public const int TicksPerDay = 72000; /* TimeOfDay, Day, Daylight: piecewise-linear */ }
```
Phase 3 removes `PlayerView.Slots` and `Crystals` (client reads `game.Inventory`).

`DelveMaterials.cs`: registers material + block state per `BlockKind` from `BlockDef.Key`/`Flags`; existing 8 keys unchanged; adds `MaterialId Material(BlockKind)`, `BlockStateId BlockState(BlockKind)`, `BlockKind KindOf(MaterialId)` (array lookup).

### 2.2 Systems (Phases 2–3)
| File | API |
|---|---|
| `Content/DelveRecipes.cs` | `static ReadOnlySpan<Recipe> All`, `static ReadOnlySpan<SmeltRecipe> Smelting` |
| `Rules/Crafting.cs` | `static bool CanCraft(Inventory, Recipe, CraftStation available)`, `static int TryCraft(Inventory, Recipe, CraftStation, int times)` |
| `Rules/FurnaceSystem.cs` | `TryOpen(Int3)`, `Get(Int3)`, `Click(Int3, int slot /*0 in,1 fuel,2 out*/, ref ItemStack cursor)`, `Step(int ticks, GameEventQueue)`, `Remove(Int3, DropSink)`, `Write(ByteWriter)`, `Read(ref ByteReader)`; max 256 |
| `Rules/Survival.cs` | `struct PlayerVitals`; `static class SurvivalRules { Step(ref PlayerVitals, in VitalsInput, double dt, out double damage); FallDamage(double); Eat(ref PlayerVitals, ItemDef) }` |
| `Rules/MiningRules.cs` | `static double BreakSeconds(BlockDef, ItemDef? tool)`, `static bool CanHarvest(BlockDef, ItemDef? tool)`, `static int RollDropCount(BlockDef, ulong seed, Int3 cell)` |
| `Rules/DelveRng.cs` | `struct DelveRng(ulong seed) { ulong Next(); int Below(int n); double Unit(); }` (Hash64) |
| `Rules/MobSystem.cs` | `MobSystem(DelveContent, ulong seed, int maxMobs = 64)`; `Step(IMobTerrain terrain, double daylight, double dt, Double3 playerFeet, bool playerAlive, GameEventQueue ev, DropSystem drops, out double damageToPlayer, out Double3 knockback)`; `TryHit(Double3 eye, Double3 dir, double reach, int damage, double knockback, out double distance)`; `CopyViews(Span<MobView>)`; `Clear()` |
| `Rules/MobAi.cs` | internal wander/chase/flee/attack state machine |
| `Rules/DropSystem.cs` | `DropSystem(int capacity = 256)`; `Spawn(ItemStack, Double3 pos, Double3 vel)`; `Step(IMobTerrain, double dt, Double3 playerFeet, Inventory, GameEventQueue)`; `CopyViews(Span<DropView>)`; `Clear()` |
| `Rules/MobTerrain.cs` | `IMobTerrain`: cell queries, `TryGetLight` and `CreateMover` for mobs and drops; implemented over `GameWorld`, or by a fake in tests. Bodies move with the engine's `BodyMover` |
| `Settings/DelveSettings.cs` | MouseSensitivity, FovDegrees, MasterVolume, MusicVolume, SfxVolume, RenderDistanceChunks; `static Load(string path)` (16 KB cap, clamp, defaults on error); `Save(string path)` (Utf8JsonWriter) |
| `DelveGame.cs` | Open, Update, Inventory, Events, Columns, Clock, Phase, Respawn(), CopyMobs, CopyDrops, OpenStation, Dispose |
| `DelveGame.Player.cs` / `.Interact.cs` / `.Save.cs` | movement (in water and lava at 0.6 speed; jump swims up, sneak dives) + vitals / timed dig, attack, place, eat, stations, SelectSlot, Craft, ClickSlot, ClickFurnace, DropCursor / record v3 (reads v2) |
| `Generation/DelveCaves.cs`, `DelveOres.cs`, `DelveFeatures.cs`, `DelveFluids.cs` | caves, ores by depth, trees/berries/mushrooms/Ember Heart chamber near y −58, water pools + lava below y −20. `DelveStrataStage` builds a whole column at once and keeps the last 4096, since callers ask cell by cell; `NoiseColumn` is `Noise.Gradient3` along a column, equal to the last bit; `DelveGenerator.Version = 2` |

Mined blocks spawn drop entities, auto-pickup within 1.5 m. Win: mine the Ember Heart (needs Ember pickaxe → Ember crystals need Iron → Copper). Play continues after the win screen.

### 2.3 Save
Player record v3 (≤16 KB, checked before parsing): `u8 ver=3 | f64 x,y,z,yaw,pitch | f64 health,hunger,saturation,air | i64 clockTick | u8 phase | i32 spawnX,Y,Z | u8 slotCount(=36) × {u16 item,u8 count,u16 durability} | u16 furnaceCount(≤256) × {i32 x,y,z, 3×slot, i32 burnLeft,burnMax,progress} | {u16 item,u8 count,u16 durability} cursor stack | u8 hasWon | u8 selectedSlot | u32 Crc32C` (v2 lacks the cursor, hasWon and selectedSlot fields and still loads). Unknown ids clear the slot; counts clamped; a record that cannot be decoded → copied to `player-damaged-<hash>.bin`, logged and shown to the player, then fresh spawn, empty inventory. Mobs and drops are not saved. Generator v1 worlds fail the identity check: client shows "This save is damaged or from another Delve version"; never deletes it; new worlds go to `saves/<name>-<seed>`. Player record v1 → treated like a damaged record.

## 3. Assets
- `samples/Delve.Assets` (BCL + RedStrata.Core, deterministic): `DelveAtlas.Layers` (`static readonly string[]`, canonical order): `block/<name>[_top|_side|_bottom]`, `item/<name>`, `mob/<kind>_<part>_<face|all>`, `ui/{heart_full,heart_half,heart_empty,food_full,food_half,food_empty,bubble,slot,slot_selected,button,button_hover,panel,arrow,flame,sun,moon}`, `fx/crack_0..9`; all 16×16 RGBA. `DelveSounds.Names`: `sounds/<snake_case GameSound>`, `music/ambient_1`, `music/ambient_2`, `music/cave`; 22050 Hz mono 16-bit. `DelveAssetSet.Build()` → in-memory RGBA layers, `DelveSoundBank.Build()` → PCM; `WriteTextures(dir)` writes PNG (`Png`) and `textures/atlas.texarray.json`, `WriteSounds(dir)` writes WAV (`Wav`).
- `tools/delve-assetgen --out samples/Delve/content --cook artifacts/delve/delve.rspak` (`tools/scripts/build-delve-assets.sh`) writes and cooks in one run. Delve.csproj copies the pak to `$(OutDir)content/delve.rspak` if it exists.
- Runtime: `--pak <path>`, else `content/delve.rspak` in `GamePlatform.Assets`; `DelveAssets.Load`; missing or mismatched → warning + `DelveAssets.Generate()` in memory. Layer index = `DelveAtlas` index (cooked TEX keeps no names).

## 4. Client (`samples/Delve`, Phase 4)
Widgets, scale, screen stack and Back handling come from `RedStrata.UI`; positions and sizes are UI units (720 high), never pixels. `DelveUi` holds the theme, text sizes, shadowed labels, item icons and cells. The screens are in `UI/`.
Screens: main (new with seed, continue, quit), pause, settings, death, win, inventory+crafting, furnace. HUD: hearts, food, air, hotbar icons, crack, toasts, depth. Audio: event → clip, music by depth/time.

Platform: `new DelveApp(options, platform).Run()`. All paths of the options go through `GamePlatform.DataPath`. `Program.cs` starts it on Windows and is the only file that names it.
Touch (`DelveApp.Touch.cs`): stick and buttons of `Input.Touch`. The hotbar is reserved for the UI, a tap selects. Screens fit 460 units of height: buttons are 64 units high, cells are 40 to 64 (`DelveUi.FitSlot`), settings have two columns, recipes and worlds scroll. The header of the inventory shows the carried stack and has a close button. `ViewGovernor` sets the radius (3 up to the setting, goal 60 frames per second); 24 frames per second only from `ThermalLevel.Severe` on.
Opening a world from the menus (`DelveApp.Loading.cs`, order of events in `LoadingFlow`): the loading screen is shown for a frame, the next frame opens the world, and the screen stays until the view is complete at a radius of 3 chunks, at most 8 s. Then the radius grows to that of the settings. The menu stays open below it for a failure and for Back, which gives up. After a suspend the game begins paused. A world from the command line opens without it.
Saving: `OnSuspend` (which also pauses), opening the pause menu, critical memory pressure, closing the world, and the autosave of `GameWorld` once a minute of play. `GameWorld.Saving` stages the player record, so the player and the world are one commit. While `DelveGame.LastSave` is a failure, the HUD shows one red line above the toasts. The next good save removes it.

## 5. Rules for all slices
Determinism (Hash64/Noise/DetMath, doubles) for worldgen and gameplay; float OK in render/audio. Fixed pools (mobs 64, drops 256, events 256, voices 32). No LINQ/closures in Update/Render. LibraryImport only. Bound all external input.

## 6. Worker pipeline (chunk jobs)

Terrain generation, lighting and meshing run on `JobScheduler` workers. API usage for games: [09](../../docs/09-game-api.md).

1. **Terrain cache (`src/RedStrata.World/Voxels/TerrainCache.cs`).** `VoxelWorld.EnableTerrainCache(JobScheduler, maxColumns = 2048)` (throws if called twice); `VoxelWorld.Terrain` returns it. Workers generate columns from the thread-safe `GeneratedField` into immutable `TerrainColumn` storage per section: uniform sections are compressed, others are a dense `ushort[4096]`. Finished columns reach the owner thread through `Pump(max)`. `Cell` reads use ready columns, overlay edits still win, and unready columns fall back to the generator, so output is identical either way. API: `Request`, `Release`, `IsReady`, `IsAreaReady` (3x3), `Pump`, `TryGetColumn`, `ReadyCount`, `InFlight`, `Failures`, `PendingCancelled`, `Capacity`, `Dispose`. `Release` cancels a queued job (skipped without generating). Released but unconsumed jobs count toward `Capacity` until `Pump` consumes them. A failed column backs off for `FailureBackoffPumps` (60) pumps before it is queued again.
2. **Mesher split (`src/RedStrata.Meshing`).** `SectionInput` is an 18^3 snapshot. `SectionMesher.Gather(cx, sy, cz, input)` runs on the owner thread (~0.23 ms). `BuildFromInput(input, buffer)` is pure and worker-safe (~1.1 ms); workers use `new SectionMesher(WorldLayout)`. `Build` = Gather + BuildFromInput, same bytes.
3. **Delve.Game.** `DelveGame` opens a `GameWorld`, which owns the workers, the terrain cache and the light, and is stepped once per simulation tick. `GameWorldOptions.ViewRadius` is the largest render distance, `DelveGame.Columns.Radius` the current one. Rules read light with `Columns.TryGetLight`; where it returns false nothing spawns.
4. **Delve client.** `DelveApp` is a `GameApp`. A `WorldView` over `DelveGame.Columns` meshes and uploads the sections on its own time budgets and also pumps terrain and light, so both go on while the game is paused. The view is released before the game.
5. **Lighting.** `ColumnStreamer` is used from the main thread only. It solves the light of columns on workers.
6. **Numbers (Release, one machine, single runs).** First 3 s average ~97-131 fps; 15 s autoplay ~152-157 fps.
7. **Open items.** `JobScheduler` allocates a `JobHandle` per `Schedule`. Edits on section corners do not re-mesh diagonal neighbours.

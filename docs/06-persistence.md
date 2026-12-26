# 06 — Persistence

## Files

```
<world>/
  world.lock                         held while a host has the world open
  manifest.rsm                       names the current files, replaced atomically
  manifest.prev.rsm                  the manifest of the commit before
  regions/r.<rx>.<rz>.<xxh64>.rsr    one region, never changed once written
  globals/<name>.<xxh64>.rsg         data outside regions, such as player records
  globals/world.<xxh64>.rsg          the world record, see below
  damaged/                           copies of damaged player records
  quarantine/                        files that no manifest names
  backups/<time>/                    complete copies of the world
```

Every file has a magic number, a version, a length and a CRC32C. The manifest lists each region and global with its hash and size, and has the format number of the whole world. A region holds a section for chunks, one for entities, one for fluid levels and one for data of the game.

The world record holds what the world was made from and what its numbers mean:
- seed, generator name and version, lowest and highest Y;
- the palette: the keys of all materials and block states that the world ever used;
- the name and version of every saved component codec that was ever registered;
- the engine version and the `SaveVersion` of the game.

## Commit

1. Changed regions and globals are encoded into immutable images.
2. The writer thread writes them as new files.
3. The new manifest replaces the old one. This is the commit point.
4. Files that neither this manifest nor the one before names are deleted.

Snapshots that arrive while a write is pending are merged into it. After a crash the world is in the state of the last manifest.

When `manifest.rsm` is missing or damaged, the world opens as the commit before it, if all files of that commit exist. `OpenedPreviousSave` is true then. Files that no manifest names go to `quarantine`, which holds at most 64 MiB or the size of the world. Without a usable manifest the world does not open, and nothing is changed.

## Versions

The current format number is 3. Each section and component codec has a version of its own. A change that older code would misread raises the format number. A change to a section raises the version of the section and adds a step to `MigrationRegistry`. Steps run in memory when a region is loaded, and the region is written in the new version when it is saved for another reason. An unknown section makes a region damaged.

A world of a newer format, a newer component version or a higher `SaveVersion` does not open: `StorageVersionException`, in `GameWorld` `WorldOpenError.Newer`. Nothing is changed.

**Format 2 and 3.** They differ only in chunks with partly filled cells and in data of the game for regions. A new world starts with 2 and gets 3 in the commit that first stores one of these. That commit deletes `manifest.prev.rsm` first, and fails and is tried again while the file cannot be deleted. So a game that uses neither writes the same bytes as before and its worlds open in older engines, and a world of format 2 is neither copied nor rewritten. The number never falls again.

**Upgrade of format 1.** It happens when the world is opened.
1. The world is copied to `backups`. The free space is checked first; the error says how much is needed. `UpgradeProgress` in the options receives the progress. The copy takes as long as copying the save directory, on the thread that opens the world.
2. The world record and format number 2 are written in one commit. A crash before it leaves format 1.

Format 1 stores no keys, so its numbers are taken in the current order of registration, and the component codecs must be the ones it was made with. Open old worlds once with a build that has the old content before you reorder, add or remove any.

**Copies.** The newest two automatic copies are kept. `SaveCatalog.Backups` lists the copies and `SaveCatalog.Restore` goes back to one while the world is closed. The current state is copied first. A state of a newer format cannot be copied, so going back is refused then.

**Tests.** `tests/RedStrata.Hosting.Tests/Fixtures` has a small world of every format. A new format adds one and changes none.

## Changes to a game

**Materials and block states.** Files store positions in the palette, not ids. Keys may be added, reordered and removed. New keys are stored with the next save. Flags may change.

A removed key leaves a placeholder. It keeps its flags, so it is still solid, and it comes back as it was when the key is registered again. `IsMissing` tells a placeholder. Only `Excavate` removes one, and `GameWorld.TryDig` then reports air. Every other write leaves it as it is: `SetSpan`, `SetBlock`, `Fill`, whole columns, fluids and edits that wait for their region. A transaction that would replace one fails. A renamed key is a removed key and a new one.

A server refuses a world with removed keys and names them, because clients number content by the registry of the game. It also does so when no such block is left.

**Component codecs.** Codecs may be added and removed. The data of a removed codec stays with its entity or player record and is read again when the codec returns. When the removed component held the position, the entity stays in the region that stores it. The reader of a codec receives the stored version. `Blittable` needs `readOlder` once its version is raised; without it a region with an older version is damaged.

**Partly filled cells.** Their heights stay in the file when a material loses `MaterialFlags.Layered`; the cells are full then. They count again when the flag returns. `MaterialFlags.Smooth` is not stored; land of a removed material is stepped.

**Numbers in your own data.** The engine cannot translate a material or block id inside a component or a player record. Store the key.

**`SaveVersion`.** A number of the game for its own data. `StoredSaveVersion` is the number of the opened save. The next save stores the new one, also when some player records were not written again, so give a record its own version too.

**Generator, seed and height.** They cannot change. A world whose generator has another name or version does not open (`WorldMismatchException`, `WorldOpenError.Incompatible`), because untouched terrain is not stored and would become different terrain. To change a generator after a release, keep the old version in the game and choose it for old worlds:
- write the new terrain as a new generator with a higher version, and leave the old class as it is;
- open a world with the new generator first and, when that throws `Incompatible`, with the old one. A refused opening changes nothing. A game can also note the generator version beside the save when it makes a world.

## Save behaviour

This is how `HostedWorld` in `RedStrata.Hosting` loads and saves.

**Residency.** A region unused for a while is written if it changed, and is then unloaded. The default (`RegionResidencyConfig.Standard()`, set through `HostedWorldOptions.Residency`) is 128 x 128 m regions and 60 s, counted in ticks. A region is in use while:
- it is inside a viewer's interest square;
- it is in memory and at most two regions from a viewer;
- an awake rigid body touches it;
- the host asked for it with `EnsureLoaded`, `EnsureRegionLoaded` or `EnsureAreaLoaded`.

`HostedWorldOptions.ResidencyFor(metres)` widens the interest square. A region whose write fails stays in memory. `MaxPinNanos` has no effect.

**Unloaded regions.**
- A column or object write into a region that is not loaded throws `InvalidOperationException`, because the edit would be lost. Load the region first.
- An edit of a single cell waits for the region. One difference remains: land that is put on a stored partly filled cell and removed again before the region loads leaves that cell partly filled, while in a loaded region the cell stays full.
- Cells read as generated terrain.
- Saved entities are destroyed and made again on return. Keep a `PersistentId`, not an `Entity`.
- An entity without a `PersistentId` is never saved. It stays over generated terrain until the game removes it, for example on `HostedWorld.RegionUnloaded`.
- Do not give a player a `PersistentId`.

**Data of the game for a region.** `HostedWorldOptions.RegionData` takes `IRegionData` objects, for example for a map of soil quality. Each has a key, a version and a size limit, and is written in one commit with the land and the entities of its region.
- `Attach` hands over the world once, when it opens. `Read` runs while a region loads and only when something is stored. Then `HostedWorld.RegionLoaded` is raised, also for a region without stored data. `Unload` tells that the data must go, and `HostedWorld.RegionUnloaded` follows.
- `HostedWorld.MarkRegionChanged` marks a change for the next save. It throws when the region is not in memory. `Read` may call it for the region it reads: a game that converts an older version does so, and the next save writes the new one.
- The key, the version and the limit of each kind are read once, when the world opens.
- A kind takes at most 16 MiB for a region, and the whole region with land and entities at most 64 MiB. A region holds at most 1024 kinds, those of unknown keys included. A region above a limit is held back as described under Saving.
- Data of a key that is not registered stays in the file. Data of a newer version makes the region damaged, so it is not overwritten.
- When `Read` throws, the region is damaged, `Unload` and `RegionUnloaded` follow and `RegionLoaded` does not.

**Saving.** An incremental save writes regions with changed voxels, fluid levels or data of the game, a changed entity section or no file yet. A full save writes every loaded region. Before writing, a save loads the regions that entities map to. Regions between which an entity moved are written together. A region that cannot be read or encoded is held back, with the regions that share an entity with it. The others are written. `HostedWorld.SaveProblem` counts what was left out, or is null. A server throws `WorldSaveException` when something was not saved. The data stays in memory for the next save.

**Saving beside the ticks.** `HostedWorld.BeginSave` copies what changed and returns. Encoding and writing happen on the storage thread while the world ticks on. A later `Tick` or `TickPaused` completes the save: `IsSaving` turns false, and `SaveError`, `SaveProblem` and `PlayerSaveError` tell the outcome. Changes made after the copy belong to the next save. `SaveAll` does the same and waits. Regions that leave memory are written beside the ticks too, and stay until they are on disk.

**Players.** The host handles `HostedWorld.Capturing`, which is raised right before regions are copied for a save or because they leave memory. It passes the player records to `StagePlayerRecord` there. They are stored in one commit with the regions, so after a crash the player and the world are at the same moment. `BeginSavePlayers` stores only the records. When a commit fails, its parts are tried one by one, so a player file that cannot be written does not hold back the world. The record then stays in memory, and `ReadPlayerRecord` returns it. `WritePlayerRecord` writes one record at once and waits.

A server calls `BeginSave` every `AutosaveSeconds` and when the game asks with `GameServerContext.RequestSave`. When a player leaves, it saves only that record. A crash before the next autosave can therefore leave this player newer than the world.

**Damaged data.**
- A damaged world record makes opening fail with `StorageCorruptException`. So does a damaged manifest when the one before cannot be used.
- A damaged region does not stop opening. It shows generated terrain, takes no edits, is never written and is logged once. An entity that belongs there is stored in the nearest undamaged region.
- A damaged player record, or one that cannot be read, is kept in the `damaged` folder of the save directory and is not overwritten there.
- A game that reads a record and finds its content wrong calls `MarkPlayerRecordDamaged`. The next write of that record first copies the old one into `damaged`.

**Fluid levels.** Fluid that was flowing goes on after a reload. Fluid without levels, such as generated lakes and that of old worlds, stands still. A world that opens with another `IFluidRule` hands it the stored levels, and the next save of a region keeps only what that rule returns.


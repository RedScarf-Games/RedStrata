# 04 — Simulation and content

## Entities

`EntityWorld` is an archetype ECS. Components are unmanaged structs.

| Id | Meaning |
| --- | --- |
| `Entity` | Index and generation. Valid in this session only |
| `NetId` | Set by the server for replication, never reused |
| `PersistentId` | Marks an entity that is saved |

A `ComponentCodecRegistry` holds one codec per component that is saved or replicated. The codec has a name, a version and flags: `Persistent`, `Replicated`, `OwnerOnly`. A reader must accept older versions.

## Systems

A system implements `ISystem`: a name, a phase and a cadence (every N ticks, with an offset). Phases run in this order:

`Input` → `PreSim` → `Movement` → `World` → `Gameplay` → `PostSim` → `Capture`

`Reads` and `Writes` declare what a system touches, and `Before` orders systems within a phase.

## Intents

A client asks for a change with an intent, an unmanaged struct that implements `IIntent`. At the start of the `Input` phase a validator accepts it or returns a reason, and systems then read the accepted ones. A rejected intent is published as `IntentRejected`. The validator does not see the player, so rules check reach and ownership ([09](09-game-api.md#commands)).

Intents cannot carry text.

## Transactions

A `WorldTransaction` groups voxel edits and entity commands. `TransactionCoordinator` commits them at one point of the tick, ordered by source and sequence. The first one to claim a key wins, later ones are rejected.

If a commit fails, voxel edits are rolled back. Entity commands that already ran are not.

## Events

`EventBus` keeps typed events for two ticks: `Current<T>` in the tick they are published and `Previous<T>` in the next.

## Content packs

A pack is a folder with `pack.json` (id, version, dependencies, priority) and JSON definitions. Packs load in dependency order. A game can also register everything from code.

- Definitions are identified by string keys such as `mygame:copper_ore`. `IdMap` gives them numbers.
- Text is in `lang/<locale>.json`, a flat table of keys. Later packs override earlier ones. `Localizer` fills `{0}` and `{name}` placeholders. Plural forms are not supported.

---
paths:
  - "src/**"
  - "tools/**"
  - "samples/**"
---

# Engine code rules

Hard constraints are in `AGENTS.md`. Layers and threads: `docs/02-architecture.md`.

- One assembly per module, `src/RedStrata.<Module>`. File-scoped namespace matches the folder. Dependencies point down the layers; `Core` depends on nothing but the BCL. No cycles.
- Explicit `using`s (no implicit usings). Nullable on, warnings are errors - fix warnings, never suppress them to pass a build.
- NativeAOT-safe: no `Reflection.Emit`, `Activator.CreateInstance(Type)`, `Type.GetType(string)`, `dynamic`, `Assembly.Load`, reflection-based `JsonSerializer`. Use `Utf8JsonWriter`, `Utf8JsonReader`, `JsonDocument` or source-gen contexts.
- No `[InlineArray]` types: in a Release build on Android only the first element survived a copy. Spell the fields out, as in `Mat4`.
- No mutable `static` state. Pass context objects instead. `static readonly` lookup tables are fine.
- File IO through `IFileSystem` / `IReadOnlyFileView`. Platform services through interfaces in `RedStrata.Platform`; implementations live in platform assemblies.
- Logging through `Logger` / `ILogSink`, metrics through `MetricsRegistry`. Never log keys, tokens or raw packets from untrusted peers.
- Background work through `JobScheduler`. State has one documented owner thread; cross-thread handoff uses explicit queues.
- Hot paths (per tick, per frame, per packet, per voxel): no LINQ, closures, boxing, `params` arrays or `new` of reference types. Use spans, `stackalloc`, pooled buffers and structs.
- Reuse Core types before writing helpers: `Int3`, `Double3`, `Aabb`, `Fixed`, `ChunkPos`, `RegionPos`, `MathX`, `LongMap<T>`, `PackedArray`, `RingBuffer<T>`, `Crc32C`, `XxHash64`.
- Coordinates: use the `MathX` floor-div and floor-mod helpers. Negative coordinates are normal.
- New packages or native libraries need a `THIRD-PARTY-NOTICES.md` entry and maintainer approval. Permissive licenses only.
- Public API that a game uses is described in `docs/09-game-api.md`. Keep it in step.

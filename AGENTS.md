# RedStrata — agent and contributor rules

RedStrata is Redscarf Games' voxel game engine (C#, .NET SDK 11 targeting `net10.0`). Design: [README](README.md) and [docs/](docs/). It is **open source** under [Apache-2.0](LICENSE), so never put secrets, NDA console code, private data or mentions of non-public Redscarf Games projects in this repository.

## Working approach

The primary agent plans, splits work into bounded pieces, delegates each piece to a subagent with owned folders, checks results against the build and tests, and integrates. Builders own disjoint files. Shared types are settled before consumers are split.

## Platforms and hard constraints

- Targets: Windows x64, Linux x64, Android (arm64), **Nintendo Switch**. The first release covers Windows and Android. Android projects live in `android/` with their own `RedStrata.Android.slnx`; build them with `tools/scripts/android.*`. Console code (NDA) lives in a separate restricted repository; engine code must only reach platform services through interfaces.
- **NativeAOT-safe everywhere** (Switch has no JIT): no `Reflection.Emit`, no runtime code generation, no dynamic assembly loading, no reflection-based serialization (no `JsonSerializer` without source-gen contexts; prefer `Utf8JsonWriter`/`JsonDocument`). Test projects may use reflection.
- **No third-party packages or native libraries** in engine assemblies without an entry in `THIRD-PARTY-NOTICES.md` and maintainer approval. Builds must restore **offline** (BCL only). Permissive licenses only; never GPL/LGPL.
- **No mutable static state** in engine assemblies (several worlds/hosts may run in one process). `static readonly` lookup tables are fine.
- **Determinism**: world generation and anything a client recomputes uses `RedStrata.Core.Determinism` (`Hash64`, `DetMath`, `Noise`), doubles only, no `Math.Sin`/`Exp`/`Pow`/`Log`/`Atan2`, no `float`, no `System.Random`, no hash-order or wall-clock dependence.
- Hot paths avoid allocation (no LINQ, closures or boxing per frame/tick); use spans, pooled buffers, structs.
- Validate all external input (network, files) before allocating; bound every count and length.

## Conventions

- `Directory.Build.props`: `LangVersion 14`, nullable enabled, **warnings are errors**, `ImplicitUsings` disabled (write explicit `using`s), XML doc generation on (CS1591 suppressed), invariant globalization.
- File-scoped namespaces matching folders: `RedStrata.<Module>[.<Area>]`.
- Public API gets XML `<summary>` docs where intent isn't obvious.
- Use Core types: `Int3`, `Double3`, `Aabb`, `Fixed` (1/256 m), `ChunkPos`, `RegionPos`, `MathX`, `LongMap<T>`, `PackedArray`, `RingBuffer<T>`, `ByteWriter`/`ByteReader`/`WireFormatException`, `Crc32C`, `XxHash64`, `Logger`/`ILogSink`, `MetricsRegistry`, `JobScheduler`, `IFileSystem`/`PhysicalFileSystem`/`IReadOnlyFileView`.

## Tests

- Framework: `tests/RedStrata.Testing` (dependency-free): `[Test]`, `Assert.*`, `TestRunner`. Each module has its own exe test project `tests/RedStrata.<Module>.Tests` (copy the shape of `tests/RedStrata.Tests`).
- Run: `dotnet run --project tests/RedStrata.<Module>.Tests [-- --filter Name]`. Slow tests use `[Test(Category = "slow")]`.
- The primary agent maintains `RedStrata.slnx`; subagents do not edit it, `Directory.Build.props` or files outside their owned folders.

## Commits

- Commit message format: `<MM/DD/YYYY>: <description>`, for example `12/23/2026: Add world view module`.
- The date is the day of the commit. The description is a short summary of the changes in English, at most 40 characters.
- One line only: no body and no trailers.
- Commit only when the user asks.

## Never

Commit, push or change git history without the user asking. Download packages or tools without approval. Put secrets, keys or tokens in code, tests or logs.

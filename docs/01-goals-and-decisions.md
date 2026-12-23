# 01 — Goals and decisions

## Goals

1. **Different games in a world of columns and cells, in weeks.** Block games are one kind, not the only one. The engine supplies the world, simulation, networking, saving, rendering, UI, input and audio. The game supplies content and rules.
2. **Large shared worlds.** Near-infinite terrain, 100–300 players per server, region streaming.
3. **One code path for every mode.** Dedicated server, LAN host and single-player run the same server code over a different transport.
4. **Modest hardware.** See the budgets below.
5. **Safe evolution.** Saves and protocols are versioned. Old worlds keep loading.
6. **Testable.** Everything except the window runs headless.

| Device | Target | Detail / LOD radius | Memory |
| --- | --- | --- | --- |
| Low-end PC (UHD 620) | 60 FPS at 720p, p95 frame ≤ 20 ms | 48 m / 256 m | ≤ 1 GB heap |
| Mid-range Android (Adreno 6xx) | 30 FPS | 48 m / 160 m | ≤ 700 MB |
| Nintendo Switch | 30 FPS | 48 m / 160 m | to be measured |

Server: tick p99 ≤ 25 ms at 20 TPS with 300 players. Network: ≤ 64 kbit/s average and ≤ 256 kbit/s peak per client. These are targets, not measurements.

**Not goals for v1:** an editor or visual scripting, several server processes per world, third-party modding.

## Decisions

1. **C# on .NET 10.** Structs, spans and SIMD suit voxel data, and NativeAOT runs on Switch, which has no JIT and no JVM.
2. **NativeAOT-safe everywhere.** No `Reflection.Emit`, runtime code generation, dynamic assembly loading or reflection-based serialization. Tests may use reflection.
3. **Base class library only.** No packages or native libraries without an entry in `THIRD-PARTY-NOTICES.md` and maintainer approval. Builds restore offline.
4. **Licensing.** RedStrata is open source under Apache-2.0. Third-party code must have a permissive license (MIT, BSD, Apache-2.0, zlib, ISC or equivalent), never GPL or LGPL.
5. **Platforms:** Windows x64, Linux x64, Android arm64, Nintendo Switch. The engine reaches the platform only through interfaces. Switch code is under NDA and lives in a separate restricted repository.
6. **UDP for networking.** Small, frequent, latest-wins updates suffer from TCP head-of-line blocking. Encryption uses BCL primitives ([05](05-networking.md)).
7. **JSON for content,** with comments and trailing commas, parsed without reflection.
8. **Code first, no editor.** A game is a C# program that references engine modules. Tools are command line programs.
9. **Own test runner.** `tests/RedStrata.Testing`, no test packages.

## Principles

- **Server-authoritative.** Clients send intents; the server validates and applies them.
- **Single writer.** One thread changes the world. Jobs work on immutable or partitioned data.
- **String keys, not enum ordinals,** identify content in files and on the wire.
- **The engine owns loops and hosts, the game owns rules.**
- **Every limit is explicit.** Counts and lengths from files or the network are checked before allocation.
- **No mutable static state.** Several worlds can run in one process.
- **Deterministic generation** ([03](03-world.md#determinism)). Ticks run in a fixed order.
- **No allocation in hot paths.**

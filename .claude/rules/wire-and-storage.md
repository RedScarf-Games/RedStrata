---
paths:
  - "src/RedStrata.Net/**"
  - "src/RedStrata.Storage/**"
  - "src/RedStrata.Replication/**"
  - "src/RedStrata.Mcp/**"
  - "src/RedStrata.Assets/**"
  - "src/RedStrata.Content/**"
  - "src/RedStrata.Server/**"
---

# Wire, file and external input rules

Details: `docs/05-networking.md`, `docs/06-persistence.md`, `docs/08-tooling.md`.

- Treat every packet, file, pak, config and MCP request as hostile. Validate before allocating. Bound every count, length, depth and index against a named constant.
- Read with `ByteReader`, write with `ByteWriter`. Malformed data throws `WireFormatException` and never crashes the host or leaks a partial state.
- Checksums: `Crc32C` for integrity, `XxHash64` for content addressing (`r.<rx>.<rz>.<xxh64>.rsr`).
- A change to a wire layout bumps the engine protocol version. A change to a file layout bumps the store format version and adds a migration or a load path for old files. Say which in the report.
- Writes that must survive a crash are atomic: write a temp file, flush, rename. The manifest is the commit point.
- Crypto goes through `ICryptoProvider`. No hand-rolled primitives. Keys and identities never reach logs or tests; tests generate their own.
- MCP listens on loopback only by default and stays disabled unless the config enables it. Every tool validates its arguments.
- Config and content JSON allow comments and trailing commas and are parsed without reflection.
- Tests cover truncated, oversized and corrupted input for every new reader.

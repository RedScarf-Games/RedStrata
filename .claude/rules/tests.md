---
paths:
  - "tests/**"
---

# Test rules

- Framework: `tests/RedStrata.Testing` (dependency-free). `[Test]`, `Assert.*`, `TestRunner`. No xUnit, NUnit or MSTest.
- One exe project per module: `tests/RedStrata.<Module>.Tests`. Copy the shape of `tests/RedStrata.Tests` for a new one; the main agent adds it to `RedStrata.slnx`.
- Run: `dotnet run --project tests/RedStrata.<Module>.Tests [-- --filter Name]`.
- Slow tests (soak, large worlds, real sockets, long timers) use `[Test(Category = "slow")]`.
- Test projects may use reflection. Engine code under test must not need it.
- Tests are deterministic: fixed seeds via `Hash64`, no wall-clock sleeps for ordering, simulated network and in-memory file system where possible.
- Use temp directories through `IFileSystem` and clean up. Never write into the repo's `world/` or read `identity.key`.
- Test the behaviour, not the mock. Cover edge cases, negative coordinates and malformed input for readers.

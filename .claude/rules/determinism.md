---
paths:
  - "src/RedStrata.Core/Determinism/**"
  - "src/RedStrata.World/**"
  - "src/RedStrata.Simulation/**"
  - "src/RedStrata.Physics/**"
  - "src/RedStrata.Meshing/**"
  - "src/RedStrata.Replication/**"
---

# Determinism rules

World generation and anything a client recomputes must give the same bits on every platform, build and run.

- Use `RedStrata.Core.Determinism`: `Hash64` for seeds and per-position randomness, `DetMath` for math, `Noise` for noise.
- Doubles only. No `float` in deterministic paths (rendering-only code is exempt).
- No `Math.Sin`, `Math.Cos`, `Math.Exp`, `Math.Pow`, `Math.Log`, `Math.Atan2` or `MathF.*`. Use `DetMath`. `Math.Sqrt`, `Math.Floor`, `Math.Abs`, `Math.Min/Max` are IEEE-exact and allowed.
- No `System.Random`, `Random.Shared`, `Guid.NewGuid`, `string.GetHashCode`, `HashCode`, `DateTime.Now`, `Stopwatch` as input.
- No iteration over `Dictionary`, `HashSet` or `LongMap<T>` where order affects the result. Sort or use ordered structures.
- No parallel reductions whose result depends on thread scheduling. Split work by position and merge in a fixed order.
- Fixed-point positions use `Fixed` (1/256 m). Convert at clear boundaries.
- A change to generation output is a format change: say so, and add a golden or seed-based test that pins the new output.

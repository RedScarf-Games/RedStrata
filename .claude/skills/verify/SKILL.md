---
name: verify
description: Full RedStrata check - build the solution with warnings as errors, then run the module test projects. Use before committing a larger change or when asked to "verify", "run all tests" or "check the build".
---

# Verify the project

Run from the repo root. Limit step 2 to the touched modules and the modules that depend on them when the scope is clear.

1. `dotnet build RedStrata.slnx`. Warnings are errors. Stop on failure.
2. Tests: `dotnet run --project tests/<Project>` for each project under `tests/` except `RedStrata.Testing`. Include slow tests only when asked.
3. AOT analyzers, only when asked or when the change touches reflection, JSON or generics-heavy code: `dotnet build RedStrata.slnx -p:RsAotAnalyzers=true`. If it needs a network restore, report that and do not download.

For a long run, delegate to the `verifier` subagent to keep output out of the main context.

Report: pass or fail per step, test totals per project, and for each failure the test name and the key error lines unchanged. Do not fix failures unless asked. Say what was not verified, for example AOT publish, Android, Switch or a real GPU.

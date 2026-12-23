# Contributing to RedStrata

Thank you for helping. Bug reports, fixes, tests and documentation are all welcome. For a larger change, open an issue first, so that we can agree on the approach before you write it.

Report security problems privately, as [SECURITY.md](SECURITY.md) says, not in an issue.

## Build and test

You need the .NET SDK named in [global.json](global.json) and the .NET 10 runtime. The build uses no packages from the internet.

```
dotnet build RedStrata.slnx
dotnet run --project tests/RedStrata.Tests
```

Every module has its own test program, `tests/RedStrata.<Module>.Tests`. Core is tested by `tests/RedStrata.Tests`. Run the tests of the modules you changed. A plain run holds only the fast tests; `-- --category gl` and `-- --category slow` run the ones that need a graphics driver or more time. [docs/08](docs/08-tooling.md) has the details and the Android build, which is a solution of its own.

To make the zips that players get on Windows (PowerShell 7):

```
tools/scripts/publish-windows.ps1
```

## Rules in short

[AGENTS.md](AGENTS.md) holds the full rules, for people and for coding agents. The ones that matter most:

- Warnings are errors. The code style is in `.editorconfig`.
- No third-party packages or native libraries without the approval of a maintainer and an entry in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Only permissive licenses, never GPL or LGPL.
- Engine code works without a JIT: no `Reflection.Emit`, no dynamic assembly loading, no reflection-based serialization.
- No mutable static state in engine assemblies.
- World generation gives the same result on every machine: use `RedStrata.Core.Determinism`, not `System.Random`, `float` or `Math.Sin`.
- Check every count and length from the network or a file before you allocate memory for it.
- No allocation per frame or tick in hot paths.
- A change of behaviour comes with a test, and with a change to `docs/` if they describe it.
- Never commit keys, passwords or private data.

## Pull requests

- Keep a pull request to one topic, and say what you tested and on which system.
- A commit message is one line, `<MM/DD/YYYY>: <description>`, with a description of at most 40 characters. Example: `12/23/2026: Add world view module`.
- Add a line to [CHANGELOG.md](CHANGELOG.md) under "Unreleased" if a user of the engine or a player would notice the change.
- The checks on GitHub must pass: the Windows build, the fast tests and the Android build.

RedStrata is licensed under the [Apache License 2.0](LICENSE). Unless you say otherwise, your contribution is under the same license.

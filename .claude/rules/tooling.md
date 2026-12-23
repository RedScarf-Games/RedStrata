# Claude Code setup

- `settings.json` is shared: permissions and env. `settings.local.json` holds per-machine values. There are no hooks: formatting, build and tests are run explicitly.
- Skill `/verify` builds the solution, runs the module tests for the touched parts and reports the result.
- Build: `dotnet build RedStrata.slnx`. Tests: `dotnet run --project tests/RedStrata.<Module>.Tests [-- --filter Name]`. Output goes to `artifacts/`.
- After adding or removing a project, regenerate the solution with `tools/scripts/update-slnx.sh` (main agent only).
- Restores are offline. Never run `dotnet add package`, `nuget` or tool installs without the user's approval.
- Tool output budget: about 80 lines per call. `BASH_MAX_OUTPUT_LENGTH` caps Bash. Use `Read` with `limit`, `Grep` with `head_limit`, and pipe build and test output through `tail` / `Select-Object -Last`. Never dump `artifacts/`, `bin/`, `obj/`, region files or cooked paks.
- Never read `identity.key` or other key files. The deny rules enforce this.
- The repo is under git (branch `main`). Until the first commit `git diff` shows nothing, so reviews read files directly. Commit only when the user asks.

# Subagents: delegate and reuse

The working approach is in `AGENTS.md`: the main agent plans, splits, delegates, checks and integrates. These are the runtime settings.

- Roles: `explorer` (find), `researcher` (trace, root cause), `architect` (design and slices), `engine-builder` (write code and tests), `verifier` (build and tests), `reviewer` (independent review), `docs-writer` (docs).
- Model per role: `haiku` for explorer and verifier. `sonnet` for researcher, engine-builder and docs-writer. `opus` for architect and reviewer.
- Effort (frontmatter): `low` for explorer, verifier and docs-writer. `high` for architect and reviewer. `medium` for the rest.
- `autoCompactWindow` (frontmatter): 100000 for explorer, verifier and docs-writer. 150000 for the rest.
- `maxTurns` (frontmatter): 20 explorer and verifier. 30 researcher, architect, reviewer and docs-writer. 60 engine-builder. A subagent that hits the limit stops. Continue it with `SendMessage` or split the task.
- Typical flow for a non-trivial change: explorer or researcher, then architect, then shared types in one engine-builder, then parallel engine-builders on disjoint folders, then verifier, then reviewer, then docs-writer.
- A fresh agent knows only its prompt. Give it the goal, owned folders or files, shared types to use, what is ruled out and what "done" looks like.
- Reuse before respawning. Continue a relevant agent with `SendMessage`.
- Split by ownership, not by step. Two agents never edit the same files at the same time. Settle shared types before consumers are split.
- Only the main agent edits `RedStrata.slnx`, `Directory.Build.props`, `global.json`, `AGENTS.md` and `.claude/`.
- A subagent summary is a claim, not proof. Check the files and rerun the build and tests.
- Small lookups and one-file edits are faster inline. Do not spawn an agent for them.
- Talk to subagents in English. Replies to the user follow the user's language.

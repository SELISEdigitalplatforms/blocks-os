# Agent instructions

- Backend is .NET 10 under `server/`; build with `dotnet build server/Blocks.slnx` (the application and its tests only).
- `db-scripts/` holds the database setup scripts (tests: `dotnet test db-scripts/tests/DbScripts.Tests`); `tools/` holds the switch-over helpers (`dotnet test tools/Tools.slnx`).
- Each NuGet package has a single version, set only in `server/Directory.Packages.props`. Projects reference packages without a version.
- `import/` (the frozen source of the five old repos) was removed in Task 26; read the cut-off source from git (`docs/import.md`). Hand-ported hotfixes are still logged in `docs/hotfix-log.md`.
- Warnings are not errors yet (as in the old repos); do not add new warnings.
- Never commit secrets (`.env`, keys, certificates, local settings). Git identity and remotes are set up already; do not change them.
- Work on a task branch and open a PR into `dev`.

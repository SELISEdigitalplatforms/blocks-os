# Agent instructions

- Backend is .NET 10 under `server/`; build with `dotnet build server/Blocks.slnx` (the application and its tests only).
- The database setup scripts (`db-scripts/`) are internal and not in this repository; the folder is git-ignored. Never commit it, seed files or exports.
- Each NuGet package has a single version, set only in `server/Directory.Packages.props`. Projects reference packages without a version.
- `import/` (the frozen source of the five old repos) was removed in Task 26; read the cut-off source from git (`docs/import.md`). Hand-ported hotfixes are still logged in `docs/hotfix-log.md`.
- Warnings are not errors yet (as in the old repos); do not add new warnings.
- Never commit secrets (`.env`, keys, certificates, local settings). Git identity and remotes are set up already; do not change them.
- Work on a task branch and open a PR into `dev`.

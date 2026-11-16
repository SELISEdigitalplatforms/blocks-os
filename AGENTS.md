# Agent instructions

- Backend is .NET 10 under `server/`; build with `dotnet build server/Blocks.slnx`.
- Each NuGet package has a single version, set only in `server/Directory.Packages.props`. Projects reference packages without a version.
- `import/` is the frozen source of the five old repos: do not edit it except to hand-port a hotfix, and log that in `docs/hotfix-log.md`. New code goes outside `import/`.
- Warnings are not errors yet (as in the old repos); do not add new warnings.
- Never commit secrets (`.env`, keys, certificates, local settings). Git identity and remotes are set up already; do not change them.
- Work on a task branch and open a PR into `dev`.

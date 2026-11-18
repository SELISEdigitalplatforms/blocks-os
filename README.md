# Blocks OS

Single repository for the Blocks OS services: one .NET 10 backend and one React frontend. It replaces the five repos blocks-os, blocks-data, blocks-logic, blocks-localization and blocks-monitor.

## Layout

- `server/` : .NET solution (`server/Blocks.slnx`) and shared build files (`Directory.Build.props`, `Directory.Packages.props`, `Directory.Build.targets`).
- The five source repos were imported at the cut-off and folded in; `import/` was removed in Task 26 (read it from git, see `docs/import.md`).
- `client/` : the React console; `sandbox/` : the function runner; `deploy/` : images and deployment; `e2e/` : Playwright suites.
- `db-scripts/` = database setup for each environment (mongosh scripts, see `db-scripts/README.md`).
- `tools/` = switch-over helpers (`tools/Tools.slnx`), to be removed after the prod switch-over.
- `docs/` : import record and `hotfix-log.md` (hotfixes ported by hand after the cut-off).

## Build

```
dotnet build server/Blocks.slnx
```

NuGet versions are central (`server/Directory.Packages.props`): one version per package. Use `-p:UseLocalGenesis=true` to build against a local `blocks-genesis-net` checkout.

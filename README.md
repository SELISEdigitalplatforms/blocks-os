# Blocks OS

Single repository for the Blocks OS services: one .NET 10 backend and one React frontend. It replaces the five repos blocks-os, blocks-data, blocks-logic, blocks-localization and blocks-monitor.

## Layout

- `server/` : .NET solution (`server/Blocks.slnx`) and shared build files (`Directory.Build.props`, `Directory.Packages.props`, `Directory.Build.targets`).
- The five source repos were imported at the cut-off and folded in; `import/` was removed in Task 26 (read it from git, see `docs/import.md`).
- `tools/import.sh` : the script that made the copy.
- `docs/` : import record and `hotfix-log.md` (hotfixes ported by hand after the cut-off).

## Build

```
dotnet build server/Blocks.slnx
```

NuGet versions are central (`server/Directory.Packages.props`): one version per package. Use `-p:UseLocalGenesis=true` to build against a local `blocks-genesis-net` checkout.

# Command palette — Blocks OS's wiring

**Read the engine guide first:** `COMMAND_PALETTE.md` in `@seliseblocks/genesis-os`
(`blocks-genesis-react`, `packages/compose-react/COMMAND_PALETTE.md`; also in
`node_modules/@seliseblocks/genesis-os/` once the package version that ships it is installed).
It holds every rule that applies to any app: layers and `needs`, the registry shapes, naming
and grouping, the arrow rule, the pick and inline-form patterns, ranking, permissions, and
the checklist for adding a command. This file lists only what is specific to Blocks OS. A
general rule written here belongs in the engine guide instead.

## The engine copy, and moving off it

Blocks OS still runs its own copy of the engine in `pages/console/palette/`, imported from
`@/pages/console/palette`. The engine now ships in genesis-os (`CommandPalette`,
`SHARED_COMMANDS`, the pick / confirm shell, from `@seliseblocks/genesis-os/components`), so the
copy can go:

1. Upgrade genesis-os to the version that ships the palette.
2. Point the three wrappers and the flows at `@seliseblocks/genesis-os/components`.
3. Move what is OS-only into the host: the group-name translation (`paletteText`, `os.console`)
   stays with the wrappers; `command.tsx` / `dialog.tsx` are not needed (genesis brings its own).
4. Delete `pages/console/palette/`.

Until then, change engine behaviour in genesis-os first and mirror it here.

## Hosts: one per shell

| Shell / layer | Wrapper | Registry it resolves |
|---|---|---|
| Console (`/app/console`) | `pages/console/console-commands.tsx` (`ConsoleCommands`, mounted by `console-route.tsx`) | `SHARED_COMMANDS` + its own `CREATE_PROJECT`; host action: show / hide the workspace city |
| Project (`/app/project/:tenantGroupId/*`) | `layouts/project-overview/project-commands.tsx` (`ProjectCommands`, opened by the project shell's search button and ⌘K) | `SHARED_COMMANDS` + `PROJECT_COMMANDS` (`layouts/project-overview/project-command-registry.ts`) |
| Dashboard (`/app/:itemId/*`) | `components/layout/command-palette/command-palette.tsx`, under `command-palette-provider.tsx` (open state, ⌘K), mounted by `layouts/app-shell/app-shell.tsx` | `SHARED_COMMANDS` + `PROJECT_COMMANDS`, resolved for whichever layer the URL is in; sections are the sidebar's (`NavSection[]`) |

Each wrapper resolves its registry inline (filter by `needs`, `ownerOnly`, `grant`, then split
into `all` / `elsewhere` by `layer` and `crossLayerOnly`), fetches projects only while open,
and adds the theme rows (`useThemePaletteActions`).

## Registries and flows

- `pages/console/palette/shared-commands.ts`: `SHARED_COMMANDS`, the rows every shell offers.
- `layouts/project-overview/project-command-registry.ts`: `PROJECT_COMMANDS`, the project
  layer's commands (environments, people, repositories, settings).
- `layouts/project-overview/flows/`: pickers and confirms for the project commands
  (`environment-flows.tsx`, `people-flows.tsx`, `repository-flows.tsx`).
- There is no dashboard-layer registry yet. A dashboard command goes in a new registry next to
  the dashboard wrapper, resolved there like the others, with `layer: "dashboard"` and
  `needs: "environment"`.

## Text and language

Every command `name` / `desc` is a getter over `consoleText` / `projectText` (the
`os.console` / `os.project-layout` namespaces), so rows follow a language switch. Never put a
literal English string in a registry. Group names are structural ids; translate them for
display with `paletteText`, never by renaming the group.

## Permissions

The project and dashboard wrappers use `useProjectPermissions(tenantGroupId)` (`can`,
`isOwner`): a `grant` hides a command when `can` says no, and `ownerOnly` when the caller isn't
the owner.

## Tests

Neither the engine copy nor the wrappers have tests here yet (the engine's unit tests live with
it in app-kit). When you add one, follow the engine guide's Testing section (mock the wrapper's imports,
stub `hasPointerCapture` and `scrollIntoView` for cmdk under jsdom), and mock
`@/components/ui-kits/tooltip/tooltip` if the rows render tooltips.

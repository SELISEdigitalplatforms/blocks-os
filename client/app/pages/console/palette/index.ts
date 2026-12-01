// The command palette: a presentational ⌘K engine. The host app resolves its own command
// registry and fetches its own projects, then renders `CommandPalette` with them. See
// `AGENTS.md` in this folder.
export {
  CommandPalette,
  type CommandPaletteProps,
  type PaletteAction,
  type PaletteNavItem,
  type PaletteNavSection,
} from "./command-palette";
export { DEFAULT_TYPEWRITER_HINTS } from "./typewriter-hints";
// Commands every host offers (Go to Console, View Profile, theme), defined once here.
export { SHARED_COMMANDS, resolveSharedCommands, useThemePaletteActions } from "./shared-commands";
export * from "./types";
export { layerHomePath, type CommandScope } from "./layer-home";
export { useCommandLayer, layerForPath } from "./use-command-layer";
export { useCommandFrecency } from "./use-command-frecency";
export { formatShortcut, matchesShortcut } from "./shortcuts";
export { scoreCommand } from "./rank";
// The pick/confirm shell a host's flows build on, and the row styling they share.
export {
  ConfirmStep,
  KBD_CLASS,
  PickerEmpty,
  PickerLoading,
  PickerRow,
  ROW_ARROW_CLASS,
  ROW_CLASS,
  ROW_ICON_CLASS,
} from "./flow-shell";

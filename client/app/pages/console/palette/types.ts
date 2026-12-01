import { type ComponentType } from "react";

/**
 * A row icon. Any component taking a class name — typed structurally rather than as a lucide
 * `LucideIcon`, so a host app on its own lucide version can pass its icons straight in.
 */
export type CommandIcon = ComponentType<{
  className?: string;
  "aria-hidden"?: boolean | "true" | "false";
}>;

/**
 * The three shells the app is built from, and the unit the palette organises itself around.
 *
 * They are not a taxonomy invented for the palette — they are the router's own three id-scoped
 * subtrees, and what a command can do depends entirely on which one you are standing in:
 *
 * - `console`    `/app/console`, `/app/profile`, … — no project selected, org token.
 * - `project`    `/app/project/:tenantGroupId/*` — a project group is in hand, org token.
 * - `dashboard`  `/app/:itemId/*` — one environment, reached by impersonating its tenant.
 *
 * The token differs per layer, so a dashboard command genuinely cannot run from the console:
 * its endpoint would be called with the wrong tenant. {@link CommandDef.needs} is what
 * enforces that, and the layer is what the palette sorts and labels by.
 */
export type CommandLayer = "console" | "project" | "dashboard";

export const LAYER_LABELS: Record<CommandLayer, string> = {
  console: "Console",
  project: "Project",
  dashboard: "Environment",
};

/** Which id a command needs before its path or mutation can be built. */
export type CommandNeeds = "none" | "project" | "environment";

/** One row a picker offers as the target of a destructive command. */
export type PickerTarget = {
  id: string;
  name: string;
  desc?: string;
  /** Carried through to the confirm step; shape is the flow's own business. */
  payload?: unknown;
};

export type PickerProps = {
  /** Resolved id for the command's `needs` — the tenant group or the environment item. */
  scopeId: string;
  onPick: (target: PickerTarget) => void;
  /** Rendered by the shell when a flow has nothing to offer. */
  renderEmpty: (message: string) => React.ReactNode;
  renderLoading: () => React.ReactNode;
};

export type ConfirmProps = {
  scopeId: string;
  target: PickerTarget;
  /** Closes the whole palette — the mutation succeeded. */
  onDone: () => void;
  /** Pops back to the picker. */
  onCancel: () => void;
};

export type FormProps = {
  scopeId: string;
  /** Closes the whole palette — the form submitted. */
  onDone: () => void;
  /** Pops back to the command list. */
  onCancel: () => void;
};

type CommandBase = {
  id: string;
  layer: CommandLayer;
  /**
   * The entity the command acts on — "People", "Users", "Captcha". A sidebar page whose
   * palette name matches joins the same group as its "View …" row, so everything about one
   * thing sits together.
   */
  group: string;
  name: string;
  desc: string;
  icon: CommandIcon;
  /** Extra terms cmdk should match on, beyond name and description. */
  keywords?: string[];
  needs: CommandNeeds;
  /** Grant the destination requires, as `[menuId, action]`. */
  grant?: [menuId: string, action: string];
  /** Owner-only, deliberately absent from the grant catalog. */
  ownerOnly?: boolean;
  /** Rendered as a hint on the row, and bound globally by the provider. */
  shortcut?: ShortcutChord;
  /** Tints the row and forces a confirm step that cannot be skipped. */
  destructive?: boolean;
  /**
   * Offered only from outside its own layer.
   *
   * For the "Go to …" jumps: standing inside a layer, the sidebar sections the palette already
   * renders cover the same destinations, so a second copy would just be a duplicate row.
   */
  crossLayerOnly?: boolean;
};

/** A chord the provider binds while the palette is closed. `⌘`/`Ctrl` is implied by `mod`. */
export type ShortcutChord = {
  mod: boolean;
  shift?: boolean;
  key: string;
};

/** Plain navigation. Receives the id its `needs` resolved to, or `""` for `none`. */
export type NavigateCommand = CommandBase & {
  kind: "navigate";
  path: (id: string) => string;
  /**
   * A plain page visit, named "View …" — and so folded into the sidebar row for the same page
   * rather than shown twice. Absent for deep links that open an action on arrival
   * (`?invite=true`), which read as the action itself.
   */
  view?: boolean;
};

/**
 * Pick a target, then confirm. Both steps are components rather than callbacks because each
 * owns React Query hooks of its own — a list query for the picker, a mutation for the confirm —
 * and hooks cannot be called from a registry entry.
 */
export type PickCommand = CommandBase & {
  kind: "pick";
  /** Heading shown above the picker list. */
  pickTitle: string;
  Picker: ComponentType<PickerProps>;
  Confirm: ComponentType<ConfirmProps>;
};

/**
 * Opens its form as a step inside the palette rather than navigating to the page that owns it.
 *
 * Safe to run in place precisely because commands are confined to their own layer: these forms
 * call environment-scoped endpoints with the impersonated tenant's token, and the only layer
 * they are offered from is the one where that token is established. The page keeps its own
 * deep link for bookmarks; the registry does not need to know about it.
 */
export type FormCommand = CommandBase & {
  kind: "form";
  formTitle: string;
  Form: ComponentType<FormProps>;
};

export type CommandDef = NavigateCommand | PickCommand | FormCommand;

/** A command resolved against the current scope, ready to render. */
export type ResolvedCommand = {
  def: CommandDef;
  /** The id `needs` resolved to — `""` when the command needs nothing. */
  scopeId: string;
  /** True when the command's layer is the one the user is standing in. */
  isCurrentLayer: boolean;
};

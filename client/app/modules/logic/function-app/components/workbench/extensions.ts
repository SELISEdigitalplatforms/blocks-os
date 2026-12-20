import { useSyncExternalStore, type ComponentType } from "react";
import type { LucideIcon } from "lucide-react";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import { TOOL_TARGET, type EditorKind, type IEditorTab } from "@/modules/logic/function-app/components/workbench/state/tab-model";

/**
 * The workbench's extension points. Feature code adds its parts here instead of editing the shell:
 *
 * - `registerView`        an activity bar icon: a side bar view (Files, Search, Changes, Problems, Guide) or a tool that
 *                         opens as a full-width editor tab (Runs, Events, Logs)
 * - `registerStatusItem`  a status bar item, left or right
 * - `registerEditorKind`  what an editor tab of a kind shows (`settings`, `runs`, …; `file` is the code editor)
 * - `registerCommand`     a named action; `runCommand(id)` calls it (header buttons, empty state cards)
 * - `openFile`, `openSettingsTab`, `openEditor`, `openTool`   open tabs from anywhere
 *
 * Each `register*` replaces an earlier entry with the same id and returns a function that removes it. The shell
 * registers its placeholders with `{ fallback: true }`, so a feature's entry with the same id always wins.
 */

interface IEntry {
  id: string;
  /** Lower comes first. */
  order?: number;
}

/** `fallback`: a default (the shell's placeholders) that any normal entry with the same id replaces, whatever the order. */
export interface IRegisterOptions {
  fallback?: boolean;
}

interface IRegistry<T extends IEntry> {
  register: (entry: T, options?: IRegisterOptions) => () => void;
  get: (id: string) => T | undefined;
  list: () => readonly T[];
  subscribe: (listener: () => void) => () => void;
}

const createRegistry = <T extends IEntry>(): IRegistry<T> => {
  const entries = new Map<string, T>();
  const fallbacks = new Map<string, T>();
  const listeners = new Set<() => void>();
  let sorted: readonly T[] = [];
  const changed = () => {
    const merged = new Map([...fallbacks, ...entries]);
    sorted = [...merged.values()].sort((a, b) => (a.order ?? 0) - (b.order ?? 0));
    listeners.forEach((listener) => listener());
  };
  return {
    register: (entry, options) => {
      const target = options?.fallback ? fallbacks : entries;
      target.set(entry.id, entry);
      changed();
      return () => {
        if (target.get(entry.id) !== entry) return;
        target.delete(entry.id);
        changed();
      };
    },
    get: (id) => entries.get(id) ?? fallbacks.get(id),
    list: () => sorted,
    subscribe: (listener) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
  };
};

const useRegistry = <T extends IEntry>(registry: IRegistry<T>) => useSyncExternalStore(registry.subscribe, registry.list, registry.list);

/* ------------------------------------------------------------------ side bar views */

interface IViewBase extends IEntry {
  /** Name in the side bar title and the activity bar tooltip (already translated or an i18n key of FUNCTION_APP_MODULE). */
  titleKey: string;
  icon: LucideIcon;
  /** Optional count on the activity bar icon (e.g. changed files); renders null for none. */
  badge?: ComponentType;
  /** The keys shown in the tooltip, e.g. "Ctrl+J" (the workbench handles them). */
  shortcut?: string;
}

/** A side bar view: its content shows in the side bar. */
export interface ISideView extends IViewBase {
  component: ComponentType;
  tool?: never;
}

/** A tool: its icon opens (or focuses) one full-width editor tab of this editor kind; the side bar stays as it is. */
export interface IToolView extends IViewBase {
  tool: EditorKind;
  component?: never;
}

export type IWorkbenchView = ISideView | IToolView;

const views = createRegistry<IWorkbenchView>();
export const registerView = (view: IWorkbenchView, options?: IRegisterOptions) => views.register(view, options);
export const useViews = () => useRegistry(views);
export const isSideView = (view: IWorkbenchView): view is ISideView => view.component !== undefined;

/* ------------------------------------------------------------------ status bar items */

export interface IStatusItem extends IEntry {
  side: "left" | "right";
  component: ComponentType;
}

const statusItems = createRegistry<IStatusItem>();
export const registerStatusItem = (item: IStatusItem, options?: IRegisterOptions) => statusItems.register(item, options);
export const useStatusItems = () => useRegistry(statusItems);

/* ------------------------------------------------------------------ editor kinds */

export interface IEditorTabProps {
  tab: IEditorTab;
  groupIndex: number;
  /** True when this tab is shown in the focused group. */
  isActiveGroup: boolean;
}

export interface IEditorKind {
  /** The tab kind (`settings`, …). */
  id: EditorKind;
  order?: number;
  /** Tab label, e.g. "create-order · Settings". */
  title: (tab: IEditorTab) => string;
  component: ComponentType<IEditorTabProps>;
  /** Tab icon (default: the settings gear). */
  icon?: LucideIcon;
  /** A tool page (Runs, Events, Logs): no breadcrumbs, and "split right" moves it instead of showing it twice. */
  tool?: boolean;
}

const editorKinds = createRegistry<IEditorKind>();
export const registerEditorKind = (kind: IEditorKind, options?: IRegisterOptions) => editorKinds.register(kind, options);
export const useEditorKinds = () => useRegistry(editorKinds);
export const editorKindOf = (kind: EditorKind) => editorKinds.get(kind);

/* ------------------------------------------------------------------ commands */

type CommandHandler = (...args: unknown[]) => unknown;

interface ICommand extends IEntry {
  run: CommandHandler;
}

const commands = createRegistry<ICommand>();

/** Ids of the commands the shell itself calls. Feature code registers handlers for them. */
export const WORKBENCH_COMMANDS = {
  GET_STARTED: "functions.getStarted",
  BROWSE_EXAMPLES: "functions.browseExamples",
  DEPLOY: "functions.deploy",
  NEW_FUNCTION: "functions.newFunction",
  /**
   * Opens a tool by id: `runs`, `events`, `logs` as editor tabs (focused if open), `problems` and `timeline` (the file
   * history in Changes) in the side bar. `SHOW_PANEL_TAB` is its older name, kept so earlier callers keep working.
   */
  OPEN_TOOL: "workbench.openTool",
  SHOW_PANEL_TAB: "workbench.openTool",
  SHOW_VIEW: "workbench.showView",
  PICK_THEME: "workbench.pickTheme",
  /** Formats the file in the active editor (Shift+Alt+F). Does nothing in a read-only editor. */
  FORMAT_DOCUMENT: "editor.formatDocument",
  /** Formats the selection in the active editor (Ctrl+K Ctrl+F). */
  FORMAT_SELECTION: "editor.formatSelection",
  /** Opens the Settings tab (no argument: home; a function id object or a file path: that function). */
  OPEN_SETTINGS: "functions.openSettings",
  /** Brings code in (a zip). Only a feature that offers it registers this; the header shows Import then. */
  IMPORT: "functions.import",
  /** Downloads the project as a zip. Only a feature that offers it registers this; the header shows Export then. */
  EXPORT: "functions.export",
} as const;

export const registerCommand = (id: string, run: CommandHandler, options?: IRegisterOptions) => commands.register({ id, run }, options);
export const hasCommand = (id: string) => commands.get(id) !== undefined;
export const useHasCommand = (id: string) => useRegistry(commands).some((command) => command.id === id);

/** Runs a command; returns false when nothing is registered for it. */
export const runCommand = (id: string, ...args: unknown[]) => {
  const command = commands.get(id);
  if (!command) return false;
  command.run(...args);
  return true;
};

/* ------------------------------------------------------------------ opening tabs */

/** Opens a workspace file in the code editor (focused group unless a group index is given). */
export const openFile = (path: string, groupIndex?: number) => useEditorStore.getState().open("file", path, groupIndex);

/**
 * Opens the settings editor for a function or middleware (`target` = its file path). The shell shows a placeholder until
 * a feature registers the `settings` editor kind with `registerEditorKind`.
 */
export const openSettingsTab = (target: string) => useEditorStore.getState().open("settings", target);

/** Opens any registered editor kind. */
export const openEditor = (kind: EditorKind, target: string, groupIndex?: number) =>
  useEditorStore.getState().open(kind, target, groupIndex);

/** Opens a tool tab (Runs, Events, Logs) once for the whole editor area: focuses it where it is open, else opens it. */
export const openTool = (kind: EditorKind) => useEditorStore.getState().reveal(kind, TOOL_TARGET);

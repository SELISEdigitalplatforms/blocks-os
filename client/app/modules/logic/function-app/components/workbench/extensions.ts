import { useSyncExternalStore, type ComponentType } from "react";
import type { LucideIcon } from "lucide-react";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import type { EditorKind, IEditorTab } from "@/modules/logic/function-app/components/workbench/state/tab-model";

/**
 * The workbench's extension points. Feature code adds its parts here instead of editing the shell:
 *
 * - `registerView`        a side bar view with its activity bar icon (Explorer, Search, Source Control, Runs, Guide)
 * - `registerPanelTab`    a bottom panel tab (RUNS, LOGS, PROBLEMS, TIMELINE)
 * - `registerStatusItem`  a status bar item, left or right
 * - `registerEditorKind`  what an editor tab of a kind shows (`settings`, …; `file` is the code editor)
 * - `registerCommand`     a named action; `runCommand(id)` calls it (header buttons, empty state cards)
 * - `openFile`, `openSettingsTab`, `openEditor`   open tabs from anywhere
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

export interface IWorkbenchView extends IEntry {
  /** Name in the side bar title and the activity bar tooltip (already translated or an i18n key of FUNCTION_APP_MODULE). */
  titleKey: string;
  icon: LucideIcon;
  /** The view's content in the side bar. */
  component: ComponentType;
  /** Optional count on the activity bar icon (e.g. changed files); renders null for none. */
  badge?: ComponentType;
}

const views = createRegistry<IWorkbenchView>();
export const registerView = (view: IWorkbenchView, options?: IRegisterOptions) => views.register(view, options);
export const useViews = () => useRegistry(views);

/* ------------------------------------------------------------------ bottom panel tabs */

export interface IPanelTab extends IEntry {
  titleKey: string;
  component: ComponentType;
}

const panelTabs = createRegistry<IPanelTab>();
export const registerPanelTab = (tab: IPanelTab, options?: IRegisterOptions) => panelTabs.register(tab, options);
export const usePanelTabs = () => useRegistry(panelTabs);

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
  TOGGLE_PANEL: "workbench.togglePanel",
  SHOW_PANEL_TAB: "workbench.showPanelTab",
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

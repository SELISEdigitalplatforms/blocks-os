import { SETTINGS_TAB_TARGET } from "@/modules/logic/function-app/constants/function-app.constant";
import {
  activeTab,
  makeTab,
  TOOL_TABS,
  TOOL_TARGET,
  type IEditorLayout,
  type IEditorTab,
} from "@/modules/logic/function-app/components/workbench/state/tab-model";

/** What the workbench remembers per person and project: the side bar view and the open tabs (in one row). */
export interface IRememberedLayout {
  view: string;
  tabs: IEditorTab[];
  activeId: string | null;
}

/** More tabs than this are not remembered (a hand-edited or very old entry cannot flood the editor). */
export const MAX_REMEMBERED_TABS = 20;

const STORAGE_PREFIX = "blocks.functions.layout";

export const layoutKey = (userId: string | null | undefined, project: string) => `${STORAGE_PREFIX}.${userId || "anonymous"}.${project}`;

const isText = (value: unknown): value is string => typeof value === "string" && value.length > 0;

/** One stored tab, or null when it is not a tab. */
const tabOf = (item: unknown): IEditorTab | null => {
  const entry = (item && typeof item === "object" ? item : {}) as Record<string, unknown>;
  return isText(entry.kind) && isText(entry.target) ? makeTab(entry.kind, entry.target) : null;
};

/** Each tab once, in order, at most MAX_REMEMBERED_TABS. */
const uniqueTabs = (list: readonly IEditorTab[]): IEditorTab[] => {
  const tabs: IEditorTab[] = [];
  for (const tab of list) {
    if (!tabs.some((known) => known.id === tab.id)) tabs.push(tab);
  }
  return tabs.slice(0, MAX_REMEMBERED_TABS);
};

/** A stored entry with every bad part dropped; null when nothing usable is left. */
export const sanitizeLayout = (raw: unknown): IRememberedLayout | null => {
  if (!raw || typeof raw !== "object") return null;
  const value = raw as Record<string, unknown>;
  const list = Array.isArray(value.tabs) ? (value.tabs as unknown[]) : [];
  const tabs = uniqueTabs(list.map(tabOf).filter((tab): tab is IEditorTab => tab !== null));
  const view = isText(value.view) ? value.view : "";
  if (!view && tabs.length === 0) return null;
  return { view, tabs, activeId: isText(value.activeId) ? value.activeId : null };
};

/** The remembered layout, or null (none yet, no project, blocked storage, bad data). */
export const readLayout = (userId: string | null | undefined, project: string): IRememberedLayout | null => {
  if (!project) return null;
  try {
    const text = globalThis.localStorage?.getItem(layoutKey(userId, project));
    return text ? sanitizeLayout(JSON.parse(text)) : null;
  } catch {
    return null;
  }
};

/** Remembers the layout; a full or blocked storage only means it is not remembered. */
export const writeLayout = (userId: string | null | undefined, project: string, layout: IRememberedLayout) => {
  if (!project) return;
  try {
    globalThis.localStorage?.setItem(layoutKey(userId, project), JSON.stringify(layout));
  } catch {
    // Best effort: the workbench works the same, it only starts fresh next time.
  }
};

/** The open tabs of all groups, left to right, each once, with the focused one. */
export const layoutOf = (layout: IEditorLayout, view: string): IRememberedLayout => {
  return { view, tabs: uniqueTabs(layout.groups.flatMap((group) => group.tabs)), activeId: activeTab(layout)?.id ?? null };
};

const TOOL_KINDS = new Set<string>(Object.values(TOOL_TABS));

/**
 * The remembered tabs that can open again: files that still exist, the tools and the Settings home. Diffs, merges and
 * guide pages are left out (they point at versions or examples that may have changed).
 */
export const restorableTabs = (remembered: IRememberedLayout, files: ReadonlySet<string>): IEditorTab[] =>
  remembered.tabs.filter((tab) => {
    if (tab.kind === "file") return files.has(tab.target);
    if (tab.kind === "settings") return tab.target === SETTINGS_TAB_TARGET;
    return tab.target === TOOL_TARGET && TOOL_KINDS.has(tab.kind);
  });

/**
 * The editor area's tabs as plain data, changed only by the pure functions below (no React), so the rules — at most two
 * groups, where a closed tab's focus goes, what a rename or delete does to open tabs — are tested on their own.
 */

/** `file` opens a workspace file in the code editor; other kinds (e.g. `settings`) are registered editors. */
export type EditorKind = "file" | "settings" | (string & {});

export interface IEditorTab {
  /** `<kind>:<target>`, unique inside a group. */
  id: string;
  kind: EditorKind;
  /** What the tab shows: a file path for `file`, the settings target for `settings`. */
  target: string;
}

export interface IEditorGroup {
  id: string;
  tabs: IEditorTab[];
  activeId: string | null;
}

export interface IEditorLayout {
  groups: IEditorGroup[];
  activeGroup: number;
}

/** The tools that open as one full-width editor tab each (not per file). */
export const TOOL_TABS = { RUNS: "runs", EVENTS: "events", LOGS: "logs" } as const;

/** The target of a tool tab: a tool is for the whole project, so there is one tab of each. */
export const TOOL_TARGET = "@project";

/** VS Code's "split right" here gives two groups side by side, never more. */
export const MAX_GROUPS = 2;

const GROUP_IDS = ["left", "right"] as const;

export const EMPTY_LAYOUT: IEditorLayout = { groups: [{ id: GROUP_IDS[0], tabs: [], activeId: null }], activeGroup: 0 };

export const tabId = (kind: EditorKind, target: string) => `${kind}:${target}`;

export const makeTab = (kind: EditorKind, target: string): IEditorTab => ({ id: tabId(kind, target), kind, target });

const withGroup = (layout: IEditorLayout, index: number, group: IEditorGroup): IEditorLayout => ({
  ...layout,
  groups: layout.groups.map((item, at) => (at === index ? group : item)),
});

const safeGroup = (layout: IEditorLayout, index: number) => Math.min(Math.max(index, 0), layout.groups.length - 1);

/** Opens a tab in a group (the active one by default): focuses it if open there, else adds it after the active tab. */
export const openTab = (layout: IEditorLayout, tab: IEditorTab, groupIndex = layout.activeGroup): IEditorLayout => {
  const index = safeGroup(layout, groupIndex);
  const group = layout.groups[index];
  if (group.tabs.some((item) => item.id === tab.id)) {
    return { ...withGroup(layout, index, { ...group, activeId: tab.id }), activeGroup: index };
  }
  const at = group.tabs.findIndex((item) => item.id === group.activeId);
  const tabs = [...group.tabs];
  tabs.splice(at + 1, 0, tab);
  return { ...withGroup(layout, index, { ...group, tabs, activeId: tab.id }), activeGroup: index };
};

export const activateTab = (layout: IEditorLayout, groupIndex: number, id: string): IEditorLayout => {
  const index = safeGroup(layout, groupIndex);
  const group = layout.groups[index];
  if (!group.tabs.some((item) => item.id === id)) return layout;
  return { ...withGroup(layout, index, { ...group, activeId: id }), activeGroup: index };
};

/** Drops empty groups (keeping at least one) and keeps the active group index valid. */
const compact = (layout: IEditorLayout): IEditorLayout => {
  const kept = layout.groups.filter((group) => group.tabs.length > 0);
  if (kept.length === layout.groups.length) return layout;
  if (kept.length === 0) return EMPTY_LAYOUT;
  const activeId = layout.groups[layout.activeGroup]?.id;
  const groups = kept.map((group, at) => ({ ...group, id: GROUP_IDS[at] }));
  const activeGroup = Math.max(0, kept.findIndex((group) => group.id === activeId));
  return { groups, activeGroup };
};

/** Closes a tab. Focus moves to the tab on its right (or left); an emptied second group closes. */
export const closeTab = (layout: IEditorLayout, groupIndex: number, id: string): IEditorLayout => {
  const index = safeGroup(layout, groupIndex);
  const group = layout.groups[index];
  const at = group.tabs.findIndex((item) => item.id === id);
  if (at < 0) return layout;
  const tabs = group.tabs.filter((item) => item.id !== id);
  const neighbour = tabs[Math.min(at, tabs.length - 1)] ?? null;
  const activeId = group.activeId === id ? (neighbour?.id ?? null) : group.activeId;
  return compact(withGroup(layout, index, { ...group, tabs, activeId }));
};

/** Closes every tab that matches, in all groups (e.g. the files a delete removed). */
export const closeTabsWhere = (layout: IEditorLayout, matches: (tab: IEditorTab) => boolean): IEditorLayout =>
  layout.groups.reduce<IEditorLayout>(
    (current, group) =>
      group.tabs.filter(matches).reduce((next, tab) => {
        const index = next.groups.findIndex((item) => item.tabs.some((other) => other.id === tab.id));
        return index < 0 ? next : closeTab(next, index, tab.id);
      }, current),
    layout,
  );

/** Opens the active tab (or the given one) in the group on the right, creating it when there is only one group. */
export const splitRight = (layout: IEditorLayout, tab?: IEditorTab): IEditorLayout => {
  const source = layout.groups[layout.activeGroup];
  const target = tab ?? source.tabs.find((item) => item.id === source.activeId);
  if (!target) return layout;
  if (layout.groups.length < MAX_GROUPS) {
    const right: IEditorGroup = { id: GROUP_IDS[1], tabs: [target], activeId: target.id };
    return { groups: [...layout.groups, right], activeGroup: 1 };
  }
  return openTab(layout, target, 1);
};

/** Focuses a tab wherever it is open (any group); opens it in the active group when it is open nowhere. */
export const revealTab = (layout: IEditorLayout, tab: IEditorTab): IEditorLayout => {
  const index = layout.groups.findIndex((group) => group.tabs.some((item) => item.id === tab.id));
  return index < 0 ? openTab(layout, tab) : activateTab(layout, index, tab.id);
};

/**
 * "Split right" for a tab that must not show twice (a tool page): it moves to the group on the right. A tab that is the
 * only one of the only group stays where it is.
 */
export const moveRight = (layout: IEditorLayout, tab: IEditorTab): IEditorLayout => {
  const from = layout.groups.findIndex((group) => group.tabs.some((item) => item.id === tab.id));
  if (from < 0 || from === MAX_GROUPS - 1) return layout;
  if (layout.groups.length === 1 && layout.groups[0].tabs.length === 1) return layout;
  const moved = closeTab(splitRight(layout, tab), from, tab.id);
  const target = moved.groups.findIndex((group) => group.tabs.some((item) => item.id === tab.id));
  return activateTab(moved, target, tab.id);
};

/** After a file or folder rename: open file tabs under the old path point to the new one. */
export const renameInTabs = (layout: IEditorLayout, from: string, to: string): IEditorLayout => {
  const isFolder = from.endsWith("/");
  const moved = (path: string) => {
    if (isFolder) return path.startsWith(from) ? `${to}${path.slice(from.length)}` : null;
    return path === from ? to : null;
  };
  const rename = (tab: IEditorTab) => {
    const next = tab.kind === "file" ? moved(tab.target) : null;
    return next ? makeTab(tab.kind, next) : tab;
  };
  return {
    ...layout,
    groups: layout.groups.map((group) => {
      const active = group.tabs.find((tab) => tab.id === group.activeId);
      return { ...group, tabs: group.tabs.map(rename), activeId: active ? rename(active).id : group.activeId };
    }),
  };
};

/** The tab in focus: the active tab of the active group. */
export const activeTab = (layout: IEditorLayout): IEditorTab | null => {
  const group = layout.groups[layout.activeGroup];
  return group?.tabs.find((tab) => tab.id === group.activeId) ?? null;
};

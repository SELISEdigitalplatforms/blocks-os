import { create } from "zustand";
import {
  activateTab,
  closeTab,
  closeTabsWhere,
  EMPTY_LAYOUT,
  makeTab,
  moveRight,
  openTab,
  renameInTabs,
  revealTab,
  splitRight,
  type EditorKind,
  type IEditorLayout,
  type IEditorTab,
} from "@/modules/logic/function-app/components/workbench/state/tab-model";

interface IEditorState {
  layout: IEditorLayout;
  open: (kind: EditorKind, target: string, groupIndex?: number) => void;
  /** Focuses the tab in whichever group has it, else opens it in the active group. */
  reveal: (kind: EditorKind, target: string) => void;
  activate: (groupIndex: number, id: string) => void;
  close: (groupIndex: number, id: string) => void;
  closeWhere: (matches: (tab: IEditorTab) => boolean) => void;
  /** Shows the tab in the right group too; with `move` it leaves its group (a tool page never shows twice). */
  split: (tab?: IEditorTab, move?: boolean) => void;
  /** Puts back remembered tabs in one group (the last one in `activeId` focused). */
  load: (tabs: IEditorTab[], activeId: string | null) => void;
  focusGroup: (groupIndex: number) => void;
  rename: (from: string, to: string) => void;
  reset: () => void;
}

/** Open tabs and groups of the editor area (one workbench on the page at a time). */
export const useEditorStore = create<IEditorState>((set) => ({
  layout: EMPTY_LAYOUT,
  open: (kind, target, groupIndex) => set(({ layout }) => ({ layout: openTab(layout, makeTab(kind, target), groupIndex) })),
  reveal: (kind, target) => set(({ layout }) => ({ layout: revealTab(layout, makeTab(kind, target)) })),
  activate: (groupIndex, id) => set(({ layout }) => ({ layout: activateTab(layout, groupIndex, id) })),
  close: (groupIndex, id) => set(({ layout }) => ({ layout: closeTab(layout, groupIndex, id) })),
  closeWhere: (matches) => set(({ layout }) => ({ layout: closeTabsWhere(layout, matches) })),
  split: (tab, move) => set(({ layout }) => ({ layout: move && tab ? moveRight(layout, tab) : splitRight(layout, tab) })),
  load: (tabs, activeId) => {
    if (tabs.length === 0) return;
    const active = tabs.some((tab) => tab.id === activeId) ? activeId : tabs[0].id;
    set({ layout: { groups: [{ id: EMPTY_LAYOUT.groups[0].id, tabs, activeId: active }], activeGroup: 0 } });
  },
  focusGroup: (groupIndex) =>
    set(({ layout }) => ({ layout: { ...layout, activeGroup: Math.min(groupIndex, layout.groups.length - 1) } })),
  rename: (from, to) => set(({ layout }) => ({ layout: renameInTabs(layout, from, to) })),
  reset: () => set({ layout: EMPTY_LAYOUT }),
}));

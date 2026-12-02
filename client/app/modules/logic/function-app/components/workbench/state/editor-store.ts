import { create } from "zustand";
import {
  activateTab,
  closeTab,
  closeTabsWhere,
  EMPTY_LAYOUT,
  makeTab,
  openTab,
  renameInTabs,
  splitRight,
  type EditorKind,
  type IEditorLayout,
  type IEditorTab,
} from "@/modules/logic/function-app/components/workbench/state/tab-model";

interface IEditorState {
  layout: IEditorLayout;
  open: (kind: EditorKind, target: string, groupIndex?: number) => void;
  activate: (groupIndex: number, id: string) => void;
  close: (groupIndex: number, id: string) => void;
  closeWhere: (matches: (tab: IEditorTab) => boolean) => void;
  split: (tab?: IEditorTab) => void;
  focusGroup: (groupIndex: number) => void;
  rename: (from: string, to: string) => void;
  reset: () => void;
}

/** Open tabs and groups of the editor area (one workbench on the page at a time). */
export const useEditorStore = create<IEditorState>((set) => ({
  layout: EMPTY_LAYOUT,
  open: (kind, target, groupIndex) => set(({ layout }) => ({ layout: openTab(layout, makeTab(kind, target), groupIndex) })),
  activate: (groupIndex, id) => set(({ layout }) => ({ layout: activateTab(layout, groupIndex, id) })),
  close: (groupIndex, id) => set(({ layout }) => ({ layout: closeTab(layout, groupIndex, id) })),
  closeWhere: (matches) => set(({ layout }) => ({ layout: closeTabsWhere(layout, matches) })),
  split: (tab) => set(({ layout }) => ({ layout: splitRight(layout, tab) })),
  focusGroup: (groupIndex) =>
    set(({ layout }) => ({ layout: { ...layout, activeGroup: Math.min(groupIndex, layout.groups.length - 1) } })),
  rename: (from, to) => set(({ layout }) => ({ layout: renameInTabs(layout, from, to) })),
  reset: () => set({ layout: EMPTY_LAYOUT }),
}));

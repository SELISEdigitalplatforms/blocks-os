import { create } from "zustand";
import { TOOL_TABS } from "@/modules/logic/function-app/components/workbench/state/tab-model";
import type { ThemeId } from "@/modules/logic/function-app/components/workbench/state/themes";

interface IWorkbenchUiState {
  /** The side bar view in use (registered view id). */
  activeView: string;
  /** The workbench is too narrow for side bar + editor: the side bar shows over the editor, closed until asked for. */
  narrow: boolean;
  /** While narrow: the side bar is open over the editor. */
  narrowSideOpen: boolean;
  themePickerOpen: boolean;
  /** A theme shown while the picker moves over it (not chosen yet). */
  previewTheme: ThemeId | null;
  setActiveView: (id: string) => void;
  setNarrow: (narrow: boolean) => void;
  setNarrowSideOpen: (open: boolean) => void;
  setThemePickerOpen: (open: boolean) => void;
  setPreviewTheme: (theme: ThemeId | null) => void;
}

export const EXPLORER_VIEW = "explorer";
/** The Runs tool id (it was the bottom panel's RUNS tab; older callers still name it so). */
export const RUNS_PANEL_TAB = TOOL_TABS.RUNS;

/** Workbench state that is not remembered between visits. */
export const useWorkbenchUi = create<IWorkbenchUiState>((set) => ({
  activeView: EXPLORER_VIEW,
  narrow: false,
  narrowSideOpen: false,
  themePickerOpen: false,
  previewTheme: null,
  setActiveView: (activeView) => set({ activeView }),
  setNarrow: (narrow) => set((state) => (state.narrow === narrow ? state : { narrow, narrowSideOpen: false })),
  setNarrowSideOpen: (narrowSideOpen) => set({ narrowSideOpen }),
  setThemePickerOpen: (themePickerOpen) => set({ themePickerOpen, previewTheme: null }),
  setPreviewTheme: (previewTheme) => set({ previewTheme }),
}));

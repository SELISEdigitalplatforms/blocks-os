import { create } from "zustand";
import type { ThemeId } from "@/modules/logic/function-app/components/workbench/state/themes";

interface IWorkbenchUiState {
  /** The side bar view in use (registered view id). */
  activeView: string;
  /** The bottom panel tab in use (registered panel tab id). */
  activePanelTab: string;
  panelMaximized: boolean;
  themePickerOpen: boolean;
  /** A theme shown while the picker moves over it (not chosen yet). */
  previewTheme: ThemeId | null;
  setActiveView: (id: string) => void;
  setActivePanelTab: (id: string) => void;
  setPanelMaximized: (maximized: boolean) => void;
  setThemePickerOpen: (open: boolean) => void;
  setPreviewTheme: (theme: ThemeId | null) => void;
}

export const EXPLORER_VIEW = "explorer";
export const RUNS_PANEL_TAB = "runs";

/** Workbench state that is not remembered between visits. */
export const useWorkbenchUi = create<IWorkbenchUiState>((set) => ({
  activeView: EXPLORER_VIEW,
  activePanelTab: RUNS_PANEL_TAB,
  panelMaximized: false,
  themePickerOpen: false,
  previewTheme: null,
  setActiveView: (activeView) => set({ activeView }),
  setActivePanelTab: (activePanelTab) => set({ activePanelTab }),
  setPanelMaximized: (panelMaximized) => set({ panelMaximized }),
  setThemePickerOpen: (themePickerOpen) => set({ themePickerOpen, previewTheme: null }),
  setPreviewTheme: (previewTheme) => set({ previewTheme }),
}));

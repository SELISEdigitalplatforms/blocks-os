import { create } from "zustand";

/** The sections of one function's settings. */
export type FunctionSettingsSection = "trigger" | "middleware" | "uses" | "limits" | "pause";

/** The project pages, for all functions (live logs are the Logs tool, not a settings page). */
export type ProjectPage = "config" | "packages" | "limits";

/** What the one Settings tab shows. */
export type SettingsPage =
  | { kind: "project"; page: ProjectPage }
  | { kind: "functions" }
  | { kind: "function"; functionId: string; section: FunctionSettingsSection }
  | { kind: "theme" }
  | { kind: "editor" };

/** The home view: Config & secrets. */
export const HOME_PAGE: SettingsPage = { kind: "project", page: "config" };

export const functionPage = (functionId: string, section: FunctionSettingsSection = "trigger"): SettingsPage => ({ kind: "function", functionId, section });

interface ISettingsNavState {
  page: SettingsPage;
  go: (page: SettingsPage) => void;
  home: () => void;
}

/** Where the Settings tab is. One tab, so one place: commands and links set it, the tab reads it. */
export const useSettingsNav = create<ISettingsNavState>((set) => ({
  page: HOME_PAGE,
  go: (page) => set({ page }),
  home: () => set({ page: HOME_PAGE }),
}));

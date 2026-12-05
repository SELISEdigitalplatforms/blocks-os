import { create } from "zustand";

/** The sections of a function's settings tab. */
export type FunctionSettingsSection = "trigger" | "middleware" | "config" | "packages" | "logs" | "pause" | "danger";

interface ISettingsSectionState {
  /** The open section per function id; a function not listed shows "trigger". */
  sections: Record<string, FunctionSettingsSection>;
  show: (functionId: string, section: FunctionSettingsSection) => void;
}

/** Which section each function's settings tab shows, so a command can open a tab on a given section. */
export const useSettingsSection = create<ISettingsSectionState>((set) => ({
  sections: {},
  show: (functionId, section) => set((state) => ({ sections: { ...state.sections, [functionId]: section } })),
}));

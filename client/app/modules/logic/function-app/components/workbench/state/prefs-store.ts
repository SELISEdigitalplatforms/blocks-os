import { create } from "zustand";
import {
  DEFAULT_PREFS,
  readPrefs,
  writePrefs,
  type IWorkbenchPrefs,
} from "@/modules/logic/function-app/components/workbench/state/prefs";

interface IPrefsState {
  /** Whose prefs are loaded (the signed-in user's id). */
  userId: string | null;
  prefs: IWorkbenchPrefs;
  /** Loads the person's stored prefs (call when the workbench opens or the person changes). */
  load: (userId: string | null) => void;
  /** Changes some prefs and stores them for this person. */
  update: (change: Partial<IWorkbenchPrefs>) => void;
}

/** The workbench prefs of the signed-in person, kept in their browser. */
export const useWorkbenchPrefs = create<IPrefsState>((set, get) => ({
  userId: null,
  prefs: { ...DEFAULT_PREFS },
  load: (userId) => set({ userId, prefs: readPrefs(userId) }),
  update: (change) => {
    const prefs = { ...get().prefs, ...change };
    set({ prefs });
    writePrefs(get().userId, prefs);
  },
}));

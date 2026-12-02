import { create } from "zustand";

interface IScmState {
  /** The version open in the Versions list (shows its files and actions). */
  selectedVersion: string | null;
  /** The file the TIMELINE panel tab shows (null = the focused editor's file). */
  timelinePath: string | null;
  /** The message typed in Source Control, kept while the view is switched away. */
  message: string;
  /** Bumped to move focus to the message box ("Save version first"). */
  focusMessage: number;
  selectVersion: (id: string | null) => void;
  setTimelinePath: (path: string | null) => void;
  setMessage: (message: string) => void;
  askForMessage: () => void;
}

/** Source control state that outlives the view (not remembered between visits). */
export const useScmStore = create<IScmState>((set) => ({
  selectedVersion: null,
  timelinePath: null,
  message: "",
  focusMessage: 0,
  selectVersion: (selectedVersion) => set({ selectedVersion }),
  setTimelinePath: (timelinePath) => set({ timelinePath }),
  setMessage: (message) => set({ message }),
  askForMessage: () => set((state) => ({ focusMessage: state.focusMessage + 1 })),
}));

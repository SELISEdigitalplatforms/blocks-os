import { create } from "zustand";

interface IScmState {
  /** The version open in the Versions list (shows its files and actions). */
  selectedVersion: string | null;
  /** The file the File history section of Changes shows (null = the focused editor's file). */
  timelinePath: string | null;
  /** The File history section is open. */
  historyOpen: boolean;
  /** The message typed in Source Control, kept while the view is switched away. */
  message: string;
  /** Bumped to move focus to the message box ("Save version first"). */
  focusMessage: number;
  selectVersion: (id: string | null) => void;
  setTimelinePath: (path: string | null) => void;
  setHistoryOpen: (open: boolean) => void;
  setMessage: (message: string) => void;
  askForMessage: () => void;
}

/** Source control state that outlives the view (not remembered between visits). */
export const useScmStore = create<IScmState>((set) => ({
  selectedVersion: null,
  timelinePath: null,
  historyOpen: false,
  message: "",
  focusMessage: 0,
  selectVersion: (selectedVersion) => set({ selectedVersion }),
  setTimelinePath: (timelinePath) => set({ timelinePath }),
  setHistoryOpen: (historyOpen) => set({ historyOpen }),
  setMessage: (message) => set({ message }),
  askForMessage: () => set((state) => ({ focusMessage: state.focusMessage + 1 })),
}));

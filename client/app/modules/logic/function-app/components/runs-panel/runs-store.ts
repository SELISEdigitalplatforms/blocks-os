import { create } from "zustand";

/** The run the RUNS panel shows (set from the Runs side bar view, or by a click in the list). */
interface IRunsUiState {
  selectedRequestId: string | null;
  select: (requestId: string | null) => void;
}

export const useRunsUi = create<IRunsUiState>((set) => ({
  selectedRequestId: null,
  select: (selectedRequestId) => set({ selectedRequestId }),
}));

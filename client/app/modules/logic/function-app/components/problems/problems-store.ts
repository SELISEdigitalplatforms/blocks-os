import { create } from "zustand";
import type { IMarkerLike } from "@/modules/logic/function-app/components/problems/problem-model";

interface IProblemsState {
  /** Markers of the open editors (TypeScript and JSON checks), read from Monaco. */
  markers: IMarkerLike[];
  /** Adds a package at its latest version; set by the mounted problems runtime, null when nothing can add it. */
  addPackage: ((name: string) => Promise<boolean>) | null;
  setMarkers: (markers: IMarkerLike[]) => void;
  setAddPackage: (add: ((name: string) => Promise<boolean>) | null) => void;
}

/** What the editors report to the PROBLEMS panel and the status bar. */
export const useProblemsStore = create<IProblemsState>((set) => ({
  markers: [],
  addPackage: null,
  setMarkers: (markers) => set({ markers }),
  setAddPackage: (addPackage) => set({ addPackage }),
}));

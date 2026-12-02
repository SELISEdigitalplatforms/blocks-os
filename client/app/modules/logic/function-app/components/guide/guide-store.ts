import { create } from "zustand";

/** What the guide remembers: which "Get started" steps a person ticked (per person, in their browser) and the open ctx item. */

const storageKey = (userId: string | null) => `functions.guide.steps.${userId ?? "anonymous"}`;

const readDone = (userId: string | null): string[] => {
  try {
    const value: unknown = JSON.parse(globalThis.localStorage?.getItem(storageKey(userId)) ?? "[]");
    return Array.isArray(value) ? value.filter((item): item is string => typeof item === "string") : [];
  } catch {
    return [];
  }
};

const writeDone = (userId: string | null, done: string[]) => {
  try {
    globalThis.localStorage?.setItem(storageKey(userId), JSON.stringify(done));
  } catch {
    // Storage blocked or full: the checks last until the page closes.
  }
};

interface IGuideState {
  userId: string | null;
  done: string[];
  /** The item the ctx reference shows. */
  referenceItem: string;
  load: (userId: string | null) => void;
  toggle: (stepId: string) => void;
  showItem: (itemId: string) => void;
}

export const useGuideStore = create<IGuideState>((set, get) => ({
  userId: null,
  done: [],
  referenceItem: "ctx.db",
  load: (userId) => set({ userId, done: readDone(userId) }),
  toggle: (stepId) => {
    const { done, userId } = get();
    const next = done.includes(stepId) ? done.filter((id) => id !== stepId) : [...done, stepId];
    set({ done: next });
    writeDone(userId, next);
  },
  showItem: (referenceItem) => set({ referenceItem }),
}));

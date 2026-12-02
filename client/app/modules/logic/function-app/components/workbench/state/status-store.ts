import { create } from "zustand";

export interface ICursor {
  line: number;
  column: number;
}

export interface IProblemCount {
  errors: number;
  warnings: number;
}

type Flush = () => Promise<unknown>;

interface IStatusState {
  /** Cursor of the focused code editor, or null when no code editor has focus. */
  cursor: ICursor | null;
  /** Files whose draft is not saved yet / being saved now. */
  dirty: string[];
  saving: string[];
  /** Files whose last save failed (shown until a save works). */
  failed: string[];
  /** Problems per file from the editor's checks. */
  problems: Record<string, IProblemCount>;
  setCursor: (cursor: ICursor | null) => void;
  setFileState: (path: string, state: { dirty?: boolean; saving?: boolean; failed?: boolean }) => void;
  setProblems: (path: string, count: IProblemCount | null) => void;
  forget: (path: string) => void;
}

const toggle = (list: string[], path: string, on: boolean | undefined) => {
  if (on === undefined || list.includes(path) === on) return list;
  return on ? [...list, path] : list.filter((item) => item !== path);
};

/** What the open editors report to the status bar and tabs: cursor, unsaved and saving files, problems. */
export const useEditorStatus = create<IStatusState>((set) => ({
  cursor: null,
  dirty: [],
  saving: [],
  failed: [],
  problems: {},
  setCursor: (cursor) => set({ cursor }),
  setFileState: (path, state) =>
    set((current) => ({
      dirty: toggle(current.dirty, path, state.dirty),
      saving: toggle(current.saving, path, state.saving),
      failed: toggle(current.failed, path, state.failed),
    })),
  setProblems: (path, count) =>
    set((current) => {
      const problems = { ...current.problems };
      if (count && count.errors + count.warnings > 0) problems[path] = count;
      else delete problems[path];
      return { problems };
    }),
  forget: (path) =>
    set((current) => {
      const problems = { ...current.problems };
      delete problems[path];
      return {
        dirty: current.dirty.filter((item) => item !== path),
        saving: current.saving.filter((item) => item !== path),
        failed: current.failed.filter((item) => item !== path),
        problems,
      };
    }),
}));

/** Sum of all files' problems. */
export const totalProblems = (problems: Record<string, IProblemCount>): IProblemCount =>
  Object.values(problems).reduce((sum, item) => ({ errors: sum.errors + item.errors, warnings: sum.warnings + item.warnings }), {
    errors: 0,
    warnings: 0,
  });

/**
 * Each open code editor registers how to save its draft now. Rename, delete and deploy call `flushDrafts()` first, so
 * nothing typed is lost or written back to a path that no longer exists.
 */
const flushers = new Map<string, Flush>();

export const registerDraftFlush = (key: string, flush: Flush) => {
  flushers.set(key, flush);
  return () => {
    if (flushers.get(key) === flush) flushers.delete(key);
  };
};

/** Saves every open draft now. Resolves when all saves ended (a failed save is reported by its editor). */
export const flushDrafts = async () => {
  await Promise.allSettled([...flushers.values()].map((flush) => flush()));
};

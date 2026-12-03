import { create } from "zustand";
import { createJSONStorage, persist, type StateStorage } from "zustand/middleware";

/** An export started in this tab and not yet reported (SPEC24 §6.2). */
export interface ITrackedExport {
  fileId: string;
  fileName: string;
  correlationId: string;
  /** Epoch ms when the export was started. */
  startedAt: number;
}

/** At most this many exports are tracked per project; the oldest is dropped beyond it. */
export const MAX_TRACKED_EXPORTS = 20;

export const EXPORT_TRACKER_STORAGE_KEY = "localization-export-tracker";

interface ExportTrackerState {
  /** Tracked exports per project tenant id. */
  byTenant: Record<string, ITrackedExport[]>;
  add: (tenantId: string, entry: ITrackedExport) => void;
  remove: (tenantId: string, fileId: string) => void;
  listFor: (tenantId: string) => ITrackedExport[];
}

const memory = new Map<string, string>();

/**
 * sessionStorage when the browser allows it; otherwise (private mode, full quota, blocked storage) an in-memory
 * map, so tracking keeps working for the life of the tab without errors (C13).
 */
export const exportTrackerStorage: StateStorage = {
  getItem: (name) => {
    try {
      return globalThis.sessionStorage.getItem(name) ?? memory.get(name) ?? null;
    } catch {
      return memory.get(name) ?? null;
    }
  },
  setItem: (name, value) => {
    memory.set(name, value);
    try {
      globalThis.sessionStorage.setItem(name, value);
    } catch {
      // kept in memory
    }
  },
  removeItem: (name) => {
    memory.delete(name);
    try {
      globalThis.sessionStorage.removeItem(name);
    } catch {
      // nothing stored
    }
  },
};

export const useExportTrackerStore = create<ExportTrackerState>()(
  persist(
    (set, get) => ({
      byTenant: {},
      add: (tenantId, entry) =>
        set((state) => {
          const others = (state.byTenant[tenantId] ?? []).filter((e) => e.fileId !== entry.fileId);
          const next = [...others, entry]
            .sort((a, b) => a.startedAt - b.startedAt)
            .slice(-MAX_TRACKED_EXPORTS);
          return { byTenant: { ...state.byTenant, [tenantId]: next } };
        }),
      remove: (tenantId, fileId) =>
        set((state) => {
          const current = state.byTenant[tenantId];
          if (!current?.some((e) => e.fileId === fileId)) return state;
          const next = current.filter((e) => e.fileId !== fileId);
          const byTenant = { ...state.byTenant };
          if (next.length > 0) byTenant[tenantId] = next;
          else delete byTenant[tenantId];
          return { byTenant };
        }),
      listFor: (tenantId) => get().byTenant[tenantId] ?? [],
    }),
    {
      name: EXPORT_TRACKER_STORAGE_KEY,
      storage: createJSONStorage(() => exportTrackerStorage),
      partialize: (state) => ({ byTenant: state.byTenant }),
    },
  ),
);

/** Starts tracking an export the server just queued (SPEC24 H5). */
export const trackStartedExport = (
  tenantId: string,
  started: { fileId: string; fileName: string; correlationId: string },
) => useExportTrackerStore.getState().add(tenantId, { ...started, startedAt: Date.now() });

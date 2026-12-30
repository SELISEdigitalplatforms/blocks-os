import { create } from "zustand";

/** One data export this browser tab started and has not downloaded yet (spec #346 §6). */
export interface PendingSchemaDataExport {
  fileId: string;
  /** The token's project when the export was requested: the file can only be fetched there. */
  projectKey: string;
  /** Shown in the "ready in another project" toast. */
  projectName: string;
  schemaName: string;
  /** The job finished while the user was outside the export's project; it downloads on return. */
  ready: boolean;
  /** A download URL request is running; another notification or project change must not start a second one. */
  downloading: boolean;
}

interface SchemaDataExportState {
  /** Keyed by file id. In memory only: a reload or a closed tab drops every entry (C11). */
  pending: Record<string, PendingSchemaDataExport>;
  add: (entry: Omit<PendingSchemaDataExport, "ready" | "downloading">) => void;
  markReady: (fileId: string) => void;
  /** Marks the entry as downloading; false when it is gone or already downloading, so only one caller proceeds. */
  claimDownload: (fileId: string) => boolean;
  remove: (fileId: string) => void;
}

/**
 * The data exports this browser tab is waiting for. Shared by the Data tab (adds an entry after a successful
 * request) and the app-level listener (downloads and removes it). Not persisted on purpose (D12).
 */
export const useSchemaDataExportStore = create<SchemaDataExportState>()((set, get) => ({
  pending: {},
  add: (entry) =>
    set((state) => ({
      pending: { ...state.pending, [entry.fileId]: { ...entry, ready: false, downloading: false } },
    })),
  markReady: (fileId) =>
    set((state) => {
      const entry = state.pending[fileId];
      if (!entry) return state;
      return { pending: { ...state.pending, [fileId]: { ...entry, ready: true } } };
    }),
  claimDownload: (fileId) => {
    const entry = get().pending[fileId];
    if (!entry || entry.downloading) return false;
    set((state) => ({ pending: { ...state.pending, [fileId]: { ...entry, downloading: true } } }));
    return true;
  },
  remove: (fileId) =>
    set((state) => {
      if (!(fileId in state.pending)) return state;
      const rest = { ...state.pending };
      delete rest[fileId];
      return { pending: rest };
    }),
}));

import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import {
  EXPORT_TRACKER_STORAGE_KEY,
  MAX_TRACKED_EXPORTS,
  exportTrackerStorage,
  trackStartedExport,
  useExportTrackerStore,
} from "./use-export-tracker-store";

const entry = (fileId: string, startedAt: number) => ({
  fileId,
  fileName: `${fileId}.csv`,
  correlationId: `c-${fileId}`,
  startedAt,
});

describe("export-tracker/use-export-tracker-store", () => {
  beforeEach(() => {
    sessionStorage.clear();
    useExportTrackerStore.setState({ byTenant: {} });
  });
  afterEach(() => vi.restoreAllMocks());

  it("C14: keeps exports per project and removes them by file id", () => {
    const store = useExportTrackerStore.getState();
    store.add("t1", entry("a", 1));
    store.add("t2", entry("b", 2));

    expect(
      useExportTrackerStore
        .getState()
        .listFor("t1")
        .map((e) => e.fileId),
    ).toEqual(["a"]);
    expect(
      useExportTrackerStore
        .getState()
        .listFor("t2")
        .map((e) => e.fileId),
    ).toEqual(["b"]);

    useExportTrackerStore.getState().remove("t1", "a");
    expect(useExportTrackerStore.getState().listFor("t1")).toEqual([]);
    expect(useExportTrackerStore.getState().listFor("t2")).toHaveLength(1);
  });

  it("keeps at most 20 exports per project, dropping the oldest", () => {
    for (let i = 0; i < MAX_TRACKED_EXPORTS + 3; i++) {
      useExportTrackerStore.getState().add("t1", entry(`f${i}`, i));
    }
    const list = useExportTrackerStore.getState().listFor("t1");
    expect(list).toHaveLength(MAX_TRACKED_EXPORTS);
    expect(list[0].fileId).toBe("f3");
  });

  it("persists to sessionStorage under its key", () => {
    trackStartedExport("t1", { fileId: "a", fileName: "a.csv", correlationId: "c" });
    expect(sessionStorage.getItem(EXPORT_TRACKER_STORAGE_KEY)).toContain('"a"');
    expect(useExportTrackerStore.getState().listFor("t1")[0].startedAt).toBeGreaterThan(0);
  });

  it("C13: falls back to memory when sessionStorage throws", () => {
    vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => {
      throw new Error("QuotaExceededError");
    });
    vi.spyOn(Storage.prototype, "getItem").mockImplementation(() => {
      throw new Error("SecurityError");
    });

    expect(() => exportTrackerStorage.setItem("k", "v")).not.toThrow();
    expect(exportTrackerStorage.getItem("k")).toBe("v");
    expect(() => useExportTrackerStore.getState().add("t1", entry("a", 1))).not.toThrow();
    expect(useExportTrackerStore.getState().listFor("t1")).toHaveLength(1);
  });
});

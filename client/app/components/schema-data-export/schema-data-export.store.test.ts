import { afterEach, describe, expect, it } from "vitest";
import { useSchemaDataExportStore } from "@/components/schema-data-export/schema-data-export.store";

const entry = (fileId: string) => ({
  fileId,
  projectKey: "p1",
  projectName: "Shop",
  schemaName: "Order",
});
const state = () => useSchemaDataExportStore.getState();

describe("useSchemaDataExportStore", () => {
  afterEach(() => useSchemaDataExportStore.setState({ pending: {} }));

  it("adds an entry as not ready and not downloading", () => {
    state().add(entry("f1"));
    expect(state().pending.f1).toEqual({ ...entry("f1"), ready: false, downloading: false });
  });

  it("keeps several entries side by side (H8)", () => {
    state().add(entry("f1"));
    state().add(entry("f2"));
    expect(Object.keys(state().pending)).toEqual(["f1", "f2"]);
  });

  it("marks an entry ready and ignores an unknown file id", () => {
    state().add(entry("f1"));
    const before = state().pending;
    state().markReady("nope");
    expect(state().pending).toBe(before);
    state().markReady("f1");
    expect(state().pending.f1.ready).toBe(true);
  });

  it("lets only the first caller claim a download (C8)", () => {
    state().add(entry("f1"));
    expect(state().claimDownload("f1")).toBe(true);
    expect(state().pending.f1.downloading).toBe(true);
    expect(state().claimDownload("f1")).toBe(false);
    expect(state().claimDownload("unknown")).toBe(false);
  });

  it("removes an entry and leaves the others; removing an unknown id changes nothing", () => {
    state().add(entry("f1"));
    state().add(entry("f2"));
    state().remove("f1");
    expect(Object.keys(state().pending)).toEqual(["f2"]);
    const before = state().pending;
    state().remove("f1");
    expect(state().pending).toBe(before);
  });

  it("persists nothing to browser storage (C11)", () => {
    state().add(entry("f1"));
    expect(JSON.stringify({ ...localStorage })).not.toContain("f1");
    expect(JSON.stringify({ ...sessionStorage })).not.toContain("f1");
  });
});

import { describe, expect, it, vi } from "vitest";
import {
  decodeDiffTarget,
  encodeDiffTarget,
  missingValues,
  revertChange,
  StaleDraftError,
  versionBadge,
  versionsSinceLive,
  withStaleRetry,
} from "@/modules/logic/function-app/components/scm/scm-logic";
import type { IWorkspaceCommit } from "@/modules/logic/function-app/types/function-app.types";

const commit = (id: string): IWorkspaceCommit => ({
  id,
  parentId: null,
  mergeBaseId: null,
  authorId: "u1",
  authorEmail: null,
  message: id,
  createdAt: "2026-12-01T10:00:00Z",
  fileCount: 1,
});

const stale = { status: 409, errors: { code: "FN_CONFLICT", message: "stale" } };

describe("version labels", () => {
  const live = { deployedCommitId: "c12", previousCommitId: "c11" };

  it("Labels_LiveAndPreviousLive_FromSettings", () => {
    expect(versionBadge("c12", live)).toBe("live");
    expect(versionBadge("c11", live)).toBe("previous");
    expect(versionBadge("c13", live)).toBeNull();
  });

  it("VersionsSinceLive_RunFromSelectedDownToLive", () => {
    const list = ["c13", "c12", "c11"].map(commit);
    expect(versionsSinceLive(list, "c13", "c12").map((item) => item.id)).toEqual(["c13", "c12"]);
    // Rolling back to an older version brings only that one.
    expect(versionsSinceLive(list, "c11", "c12").map((item) => item.id)).toEqual(["c11"]);
    expect(versionsSinceLive(list, "c12", null).map((item) => item.id)).toEqual(["c12", "c11"]);
  });
});

describe("diff tab target", () => {
  it("RoundTrips_NewFileWithoutFrom", () => {
    const target = { path: "lib/a.ts", from: null, to: "draft" };
    expect(decodeDiffTarget(encodeDiffTarget(target))).toEqual(target);
  });

  it("RefusesTarget_WithoutPath", () => {
    expect(decodeDiffTarget("c1|draft|")).toBeNull();
  });
});

describe("revertChange", () => {
  const original = ["a", "b", "c"].join("\n");

  it("PutsBack_ChangedLines", () => {
    const modified = ["a", "B!", "c"].join("\n");
    const change = { originalStartLineNumber: 2, originalEndLineNumber: 2, modifiedStartLineNumber: 2, modifiedEndLineNumber: 2 };
    expect(revertChange(original, modified, change)).toBe(original);
  });

  it("RemovesInsertedLines", () => {
    const modified = ["a", "new", "b", "c"].join("\n");
    const change = { originalStartLineNumber: 1, originalEndLineNumber: 0, modifiedStartLineNumber: 2, modifiedEndLineNumber: 2 };
    expect(revertChange(original, modified, change)).toBe(original);
  });

  it("RestoresDeletedLines", () => {
    const modified = ["a", "c"].join("\n");
    const change = { originalStartLineNumber: 2, originalEndLineNumber: 2, modifiedStartLineNumber: 1, modifiedEndLineNumber: 0 };
    expect(revertChange(original, modified, change)).toBe(original);
  });
});

describe("withStaleRetry", () => {
  it("StaleVersion_ThrowsStaleDraftError_AndNeverSendsAgain", async () => {
    const run = vi.fn().mockRejectedValue(stale);
    await expect(withStaleRetry(7, run)).rejects.toBeInstanceOf(StaleDraftError);
    expect(run).toHaveBeenCalledTimes(1);
    expect(run).toHaveBeenCalledWith(7);
  });

  it("Success_ReturnsTheResult", async () => {
    await expect(withStaleRetry(7, vi.fn().mockResolvedValue("ok"))).resolves.toBe("ok");
  });

  it("OtherErrors_PassThrough", async () => {
    const run = vi.fn().mockRejectedValue({ status: 500 });
    await expect(withStaleRetry(7, run)).rejects.toEqual({ status: 500 });
    expect(run).toHaveBeenCalledTimes(1);
  });
});

describe("missingValues", () => {
  it("Lists_UnsetSecretsAndConfig_IgnoringCaseOfKeys", () => {
    const status = { config: { vat_rate: { set: false }, REGION: { set: true } }, secrets: { PAYMENT_API_KEY: { set: false } } };
    expect(missingValues(status, ["VAT_RATE", "REGION"], ["PAYMENT_API_KEY"])).toEqual([
      { name: "PAYMENT_API_KEY", kind: "secret" },
      { name: "VAT_RATE", kind: "config" },
    ]);
  });
});

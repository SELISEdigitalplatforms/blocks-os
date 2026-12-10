import { beforeEach, describe, expect, it, vi } from "vitest";

const fn = vi.hoisted(() => ({ fnRequest: vi.fn() }));
vi.mock("@/modules/logic/function-app/services/fn-service.client", () => fn);
const scm = vi.hoisted(() => ({ getDiff: vi.fn() }));
vi.mock("@/modules/logic/function-app/components/scm/scm.service", () => ({ scmService: scm }));

import { fnRules } from "@/modules/logic/function-app/hooks/fn-rules-store";
import { changedCodeFiles, runScan, securityScanService } from "@/modules/logic/function-app/services/security-scan.service";
import type { IWorkspaceDiffEntry } from "@/modules/logic/function-app/types/function-app.types";

const A_TS = "functions/a.ts";
const instant = { sleep: () => Promise.resolve(), now: () => 0, isActive: () => true };
const entry = (path: string, status: IWorkspaceDiffEntry["status"] = "added", newContent: string | null = "x"): IWorkspaceDiffEntry => ({ path, status, oldContent: null, newContent });

describe("security scans against the Function BE", () => {
  beforeEach(() => {
    fn.fnRequest.mockReset();
    scm.getDiff.mockReset();
  });

  it("StartsAScan_ThenReadsItUntilDone", async () => {
    fn.fnRequest
      .mockResolvedValueOnce({ scanId: "s1" })
      .mockResolvedValueOnce({ scanId: "s1", kind: "packages", status: "running" })
      .mockResolvedValueOnce({ scanId: "s1", kind: "packages", status: "done", result: { results: [{ name: "a" }] } });

    const answer = await runScan("packages", { packages: [] }, instant);

    expect(answer).toEqual({ status: "done", result: { results: [{ name: "a" }] } });
    expect(fn.fnRequest).toHaveBeenNthCalledWith(1, "/scans/packages", { method: "POST", body: { packages: [] } });
    expect(fn.fnRequest).toHaveBeenNthCalledWith(3, "/scans/s1");
  });

  it("ScanServerDown_IsUnavailable_NotBroken", async () => {
    fn.fnRequest.mockResolvedValueOnce({ scanId: "s1" }).mockResolvedValueOnce({ scanId: "s1", status: "failed", error: { code: "FN_SCAN_UNAVAILABLE" } });
    expect((await runScan("code", {}, instant)).status).toBe("unavailable");

    fn.fnRequest.mockRejectedValueOnce(Object.assign(new Error("busy"), { status: 429 }));
    expect((await runScan("code", {}, instant)).status).toBe("unavailable");

    fn.fnRequest.mockRejectedValueOnce(Object.assign(new Error("bad"), { status: 400 }));
    expect((await runScan("code", {}, instant)).status).toBe("failed");
  });

  it("StopsAsking_WhenTheCallerNoLongerWaits", async () => {
    let active = true;
    fn.fnRequest.mockResolvedValueOnce({ scanId: "s1" });

    const pending = runScan("code", {}, { ...instant, sleep: () => { active = false; return Promise.resolve(); }, isActive: () => active });

    expect((await pending).status).toBe("unavailable");
    expect(fn.fnRequest).toHaveBeenCalledTimes(1);
  });

  it("CodeCheck_SendsOnlyAddedOrChangedTsSources_WithinTheLimits", () => {
    const files = changedCodeFiles([
      entry("functions/b.ts", "modified"),
      entry(A_TS),
      entry("functions/gone.ts", "deleted", null),
      entry("lib/types.d.ts"),
      entry(".blocks/functions/a.json"),
      entry("package.json"),
    ]);
    expect(files.map((file) => file.path)).toEqual([A_TS, "functions/b.ts"]);

    const maxFiles = fnRules().earlyScan.maxFiles;
    const many = Array.from({ length: maxFiles + 5 }, (_, i) => entry(`functions/f${String(i).padStart(3, "0")}.ts`));
    expect(changedCodeFiles(many)).toHaveLength(maxFiles);
  });

  it("CodeCheck_OfAVersion_ComparesWithItsParent_AndSkipsTheCallWithoutChangedCode", async () => {
    scm.getDiff.mockResolvedValue([entry(".blocks/functions/a.json")]);

    const view = await securityScanService.scanCommit({ id: "c2", parentId: "c1" }, instant);

    expect(scm.getDiff).toHaveBeenCalledWith({ from: "c1", to: "c2" });
    expect(view).toEqual({ commitId: "c2", status: "done", findings: [], durationMs: 0 });
    expect(fn.fnRequest).not.toHaveBeenCalled();
  });

  it("CodeCheck_ReturnsTheFindings", async () => {
    scm.getDiff.mockResolvedValue([entry(A_TS, "added", "eval(x)")]);
    const finding = { ruleId: "FN_SAST_EVAL", severity: "error", path: A_TS, line: 1, message: "m", fix: "f" };
    fn.fnRequest.mockResolvedValueOnce({ scanId: "s1" }).mockResolvedValueOnce({ scanId: "s1", status: "done", result: { findings: [finding], durationMs: 12 } });

    const view = await securityScanService.scanCommit({ id: "c1", parentId: null }, instant);

    expect(fn.fnRequest).toHaveBeenNthCalledWith(1, "/scans/code", { method: "POST", body: { files: [{ path: A_TS, content: "eval(x)" }] } });
    expect(view).toEqual({ commitId: "c1", status: "done", findings: [finding], durationMs: 12 });
  });
});

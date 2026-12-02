import { describe, expect, it, vi } from "vitest";
import { POLL_LIMIT_MS, pollCommitScan, type IPollDeps } from "@/modules/logic/function-app/components/problems/security-scan-poll";
import type { ICodeScanView, ScanStatus } from "@/modules/logic/function-app/types/security-scan.types";

const COMMIT = "c1";
const view = (status: ScanStatus): ICodeScanView => ({ commitId: COMMIT, status, findings: [], durationMs: 0 });

/** A fake clock: each sleep moves time forward by the wait. */
const deps = (fetch: IPollDeps["fetch"], isActive: () => boolean = () => true): IPollDeps & { waits: number[] } => {
  let time = 0;
  const waits: number[] = [];
  return {
    fetch,
    isActive,
    now: () => time,
    sleep: async (ms) => {
      waits.push(ms);
      time += ms;
    },
    waits,
  };
};

describe("pollCommitScan", () => {
  it("keeps asking while pending, slower each time, and stops at done", async () => {
    const fetch = vi.fn().mockResolvedValueOnce(view("pending")).mockResolvedValueOnce(view("pending")).mockResolvedValueOnce(view("done"));
    const run = deps(fetch);

    const result = await pollCommitScan(COMMIT, run);

    expect(result?.status).toBe("done");
    expect(fetch).toHaveBeenCalledTimes(3);
    expect(run.waits).toEqual([1000, 2000, 3000]);
  });

  it("stops at unavailable (the service is down): no more asks", async () => {
    const fetch = vi.fn().mockResolvedValue(view("unavailable"));

    expect((await pollCommitScan(COMMIT, deps(fetch)))?.status).toBe("unavailable");
    expect(fetch).toHaveBeenCalledTimes(1);
  });

  it("a failed ask is tried again, not shown as an error", async () => {
    const fetch = vi.fn().mockRejectedValueOnce(new Error("offline")).mockResolvedValueOnce(view("done"));

    expect((await pollCommitScan(COMMIT, deps(fetch)))?.status).toBe("done");
  });

  it("gives up after 2 minutes of pending", async () => {
    const fetch = vi.fn().mockResolvedValue(view("pending"));
    const run = deps(fetch);

    expect(await pollCommitScan(COMMIT, run)).toBeNull();
    expect(run.waits.reduce((sum, ms) => sum + ms, 0)).toBeGreaterThanOrEqual(POLL_LIMIT_MS);
    expect(run.waits.reduce((sum, ms) => sum + ms, 0)).toBeLessThan(POLL_LIMIT_MS + 10_000);
  });

  it("stops when a newer version replaced it", async () => {
    const fetch = vi.fn().mockResolvedValue(view("pending"));
    let active = true;
    const run = deps(fetch, () => active);
    fetch.mockImplementation(async () => {
      active = false;
      return view("pending");
    });

    expect(await pollCommitScan(COMMIT, run)).toBeNull();
    expect(fetch).toHaveBeenCalledTimes(1);
  });
});

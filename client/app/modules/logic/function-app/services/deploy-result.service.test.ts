import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { createServiceMock } from "@/modules/logic/function-app/test-utils/function-app-fixtures";
import type { IDeployEntry } from "@/modules/logic/function-app/types/function-app.types";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
    return service.current;
  },
}));
// The Function BE and gateway call services: the same mock answers them.
vi.mock("@/modules/logic/function-app/services/function-be.service", () => ({
  get functionBeService() {
    return service.current;
  },
}));
vi.mock("@/modules/logic/function-app/services/function-call.service", () => ({
  get functionCallService() {
    return service.current;
  },
}));

import { deployToCatchUp, RECORD_LIVE_RETRY_DELAYS_MS, recordDeployResult } from "@/modules/logic/function-app/services/deploy-result.service";

const ROLLBACK = "rollback";
const SUCCEEDED = "succeeded";

const entry = (patch: Partial<IDeployEntry>): IDeployEntry => ({
  deployId: "d1",
  tenantId: "t1",
  kind: "deploy",
  commitId: "c1",
  buildId: "b1",
  requestedBy: null,
  requestedAt: "2026-12-06T10:00:00Z",
  status: SUCCEEDED,
  stage: "done",
  errorCode: null,
  finishedAt: "2026-12-06T10:02:00Z",
  ...patch,
});

describe("recordDeployResult", () => {
  beforeEach(() => {
    service.current = createServiceMock();
  });

  it("ARollbackWithoutCommit_TakesTheCommitOfTheDeployThatBuiltTheSameBuild", async () => {
    service.current.getDeploys.mockResolvedValue({ items: [entry({ deployId: "d2", buildId: "b2", commitId: "c2" }), entry({})], totalCount: 2 });

    await recordDeployResult({ deployId: "r1", kind: ROLLBACK, status: SUCCEEDED, buildId: "b1" });

    expect(service.current.recordLive).toHaveBeenCalledWith({ deployId: "r1", kind: ROLLBACK, commitId: "c1", lockfile: null });
    expect(service.current.getDeployLockfile).not.toHaveBeenCalled();
  });

  it("ARollbackWhoseCommitCannotBeTold_RecordsNothing_SoTheLiveCommitIsNeverGuessed", async () => {
    service.current.getDeploys.mockResolvedValue({ items: [], totalCount: 0 });

    expect(await recordDeployResult({ deployId: "r1", kind: ROLLBACK, status: SUCCEEDED, buildId: "b9" })).toBeNull();
    expect(service.current.recordLive).not.toHaveBeenCalled();
  });

  it("ADeployThatDidNotSucceed_RecordsNothing", async () => {
    expect(await recordDeployResult({ deployId: "d1", kind: "deploy", status: "failed", commitId: "c1" })).toBeNull();
    expect(service.current.recordLive).not.toHaveBeenCalled();
  });

  it("ALockfileThatCannotBeRead_StopsTheRecord_SoItIsTriedAgainLater", async () => {
    service.current.getDeployLockfile.mockRejectedValue(new Error("503"));

    await expect(recordDeployResult({ deployId: "d1", kind: "deploy", status: SUCCEEDED, commitId: "c1" })).rejects.toThrow("503");
    expect(service.current.recordLive).not.toHaveBeenCalled();
  });
});

describe("recordDeployResult retries", () => {
  const ROLLBACK_DONE = { deployId: "r1", kind: ROLLBACK, status: SUCCEEDED, commitId: "c1" } as const;

  beforeEach(() => {
    service.current = createServiceMock();
    vi.useFakeTimers();
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it("ACallThatFailsWithoutAnswerOrWithAServerError_IsTriedAgain_SoActionsDoNotStayOnTheOldVersion", async () => {
    service.current.recordLive
      .mockRejectedValueOnce(new TypeError("Failed to fetch"))
      .mockRejectedValueOnce({ status: 503 })
      .mockResolvedValueOnce({});

    const done = recordDeployResult(ROLLBACK_DONE);
    await vi.runAllTimersAsync();

    await expect(done).resolves.toEqual({});
    expect(service.current.recordLive).toHaveBeenCalledTimes(3);
  });

  it("ABadRequest_IsNotTriedAgain", async () => {
    service.current.recordLive.mockRejectedValue({ status: 400 });

    await expect(recordDeployResult(ROLLBACK_DONE)).rejects.toEqual({ status: 400 });
    expect(service.current.recordLive).toHaveBeenCalledTimes(1);
  });

  it("GivesUpAfterTheLastTry", async () => {
    service.current.recordLive.mockRejectedValue({ status: 500 });

    const done = recordDeployResult(ROLLBACK_DONE);
    const settled = expect(done).rejects.toEqual({ status: 500 });
    await vi.runAllTimersAsync();

    await settled;
    expect(service.current.recordLive).toHaveBeenCalledTimes(RECORD_LIVE_RETRY_DELAYS_MS.length + 1);
  });
});

describe("deployToCatchUp", () => {
  it("TheNewestSucceededDeploy_WhenOsRecordedAnOlderOneOrNone", () => {
    const items = [entry({ deployId: "d3", status: "failed" }), entry({ deployId: "d2" }), entry({ deployId: "d1" })];

    expect(deployToCatchUp(items, "d1")?.deployId).toBe("d2");
    expect(deployToCatchUp(items, null)?.deployId).toBe("d2");
    expect(deployToCatchUp(items, "gone-from-the-page")?.deployId).toBe("d2");
  });

  it("Nothing_WhenTheNewestSucceededIsRecorded_OrNoneSucceeded", () => {
    expect(deployToCatchUp([entry({ deployId: "d2" }), entry({ deployId: "d1" })], "d2")).toBeNull();
    expect(deployToCatchUp([entry({ status: "failed" })], null)).toBeNull();
  });
});

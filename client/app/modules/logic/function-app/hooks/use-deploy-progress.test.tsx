import { beforeEach, describe, expect, it, vi } from "vitest";
import { renderHook, waitFor } from "@testing-library/react";
import { createServiceMock } from "@/modules/logic/function-app/test-utils/function-app-fixtures";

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

import { DEPLOY_POLL_MS, useDeployProgress } from "@/modules/logic/function-app/hooks/use-deploy-progress";

describe("useDeployProgress", () => {
  beforeEach(() => {
    service.current = createServiceMock();
    service.current.openStream.mockRejectedValue(new Error("stream 502"));
  });

  it("StopsPollingWhenTheServiceHasNoSuchDeploy_EmptyAnswer", async () => {
    service.current.getDeploy.mockResolvedValue(null);
    const { result } = renderHook(() => useDeployProgress("d1"));

    await waitFor(() => expect(result.current.isMissing).toBe(true));
    await new Promise((resolve) => setTimeout(resolve, DEPLOY_POLL_MS + 300));
    expect(service.current.getDeploy).toHaveBeenCalledTimes(1);
  });

  it("StopsPollingOn404", async () => {
    service.current.getDeploy.mockRejectedValue(Object.assign(new Error("not found"), { status: 404 }));
    const { result } = renderHook(() => useDeployProgress("d1"));

    await waitFor(() => expect(result.current.isMissing).toBe(true));
    await new Promise((resolve) => setTimeout(resolve, DEPLOY_POLL_MS + 300));
    expect(service.current.getDeploy).toHaveBeenCalledTimes(1);
  });

  it("KeepsPollingAfterAServerError", async () => {
    service.current.getDeploy.mockRejectedValue(Object.assign(new Error("boom"), { status: 500 }));
    const { result, unmount } = renderHook(() => useDeployProgress("d1"));

    await waitFor(() => expect(service.current.getDeploy).toHaveBeenCalledTimes(2), { timeout: DEPLOY_POLL_MS + 2000 });
    expect(result.current.isMissing).toBe(false);
    unmount();
  });
});

describe("useDeployProgress reconnect", () => {
  const stageEvent = (id: string, status: string, stage: string) =>
    `id: ${id}\nevent: stage\ndata: ${JSON.stringify({ deployId: "d1", tenantId: "T", kind: "deploy", status, stage, createdAt: "x", updatedAt: "x", warnings: [] })}\n\n`;
  const body = (text: string) =>
    new ReadableStream<Uint8Array>({
      start(controller) {
        controller.enqueue(new TextEncoder().encode(text));
        controller.close();
      },
    });

  beforeEach(() => {
    service.current = createServiceMock();
  });

  it("OpensTheStreamAgainWithLastEventId_WhenItEndsBeforeTheDeployIsOver", async () => {
    service.current.openStream
      .mockResolvedValueOnce(body(stageEvent("t1/running/building", "running", "building")))
      .mockResolvedValueOnce(body(stageEvent("t2/succeeded/done", "succeeded", "done")));
    const { result } = renderHook(() => useDeployProgress("d1"));

    await waitFor(() => expect(result.current.outcome).toBe("succeeded"), { timeout: 4000 });
    expect(service.current.openStream).toHaveBeenNthCalledWith(1, "/deploys/d1/events", expect.anything(), null);
    expect(service.current.openStream).toHaveBeenNthCalledWith(2, "/deploys/d1/events", expect.anything(), "t1/running/building");
    expect(service.current.getDeploy).not.toHaveBeenCalled();
  });

  it("ReadsTheRecordInstead_WhenTheStreamIsRefusedForGood", async () => {
    service.current.openStream.mockResolvedValueOnce(body(stageEvent("t1", "running", "building"))).mockRejectedValue(Object.assign(new Error("no"), { status: 403 }));
    service.current.getDeploy.mockResolvedValue({ deployId: "d1", tenantId: "T", kind: "deploy", status: "succeeded", stage: "done", createdAt: "x", updatedAt: "x", warnings: [] });
    const { result } = renderHook(() => useDeployProgress("d1"));

    await waitFor(() => expect(result.current.outcome).toBe("succeeded"), { timeout: 4000 });
    expect(service.current.openStream).toHaveBeenCalledTimes(2);
  });
});

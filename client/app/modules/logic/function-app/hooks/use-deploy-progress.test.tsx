import { beforeEach, describe, expect, it, vi } from "vitest";
import { renderHook, waitFor } from "@testing-library/react";
import { createServiceMock } from "@/modules/logic/function-app/test-utils/function-app-fixtures";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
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

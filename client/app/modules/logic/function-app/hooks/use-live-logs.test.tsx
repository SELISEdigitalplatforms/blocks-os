import { beforeEach, describe, expect, it, vi } from "vitest";
import { renderHook, waitFor } from "@testing-library/react";
import { createServiceMock, sseBody } from "@/modules/logic/function-app/test-utils/function-app-fixtures";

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

import { MAX_LIVE_LOG_LINES, useLiveLogs } from "@/modules/logic/function-app/hooks/use-live-logs";

const log = (message: string) => ({
  event: "log",
  data: { requestId: "r1", functionId: "f1", level: "info", message, at: "2026-12-02T10:00:00Z", podName: "p1" },
});

describe("useLiveLogs", () => {
  beforeEach(() => {
    service.current = createServiceMock();
  });

  it("keeps only the last 500 lines", async () => {
    const events = Array.from({ length: MAX_LIVE_LOG_LINES + 20 }, (_, index) => log(`line ${index}`));
    service.current.openFunctionLogs.mockImplementation(() => new Promise(() => undefined));
    service.current.openFunctionLogs.mockResolvedValueOnce(sseBody(events));
    const { result } = renderHook(() => useLiveLogs("f1", true));

    await waitFor(() => expect(result.current.lines.at(-1)?.message).toBe(`line ${MAX_LIVE_LOG_LINES + 19}`));
    expect(result.current.lines).toHaveLength(MAX_LIVE_LOG_LINES);
    expect(result.current.lines[0].message).toBe("line 20");
  });

  it("opens the stream again after it ends", async () => {
    service.current.openFunctionLogs.mockImplementation(() => Promise.resolve(sseBody([{ event: "ready", data: {} }])));
    const { unmount } = renderHook(() => useLiveLogs("f1", true));

    await waitFor(() => expect(service.current.openFunctionLogs).toHaveBeenCalledTimes(2), { timeout: 3000 });
    unmount();
  });

  it("opens nothing while disabled", () => {
    renderHook(() => useLiveLogs("f1", false));
    expect(service.current.openFunctionLogs).not.toHaveBeenCalled();
  });
});

describe("useLiveLogs final answers", () => {
  beforeEach(() => {
    service.current = createServiceMock();
  });

  it.each([401, 403, 404, 429])("StopsForGoodOn%i_WithoutAnotherTry", async (status) => {
    service.current.openFunctionLogs.mockRejectedValue(Object.assign(new Error(`stream ${status}`), { status }));
    const { result } = renderHook(() => useLiveLogs("f1", true));

    await waitFor(() => expect(result.current.status).toBe("stopped"));
    expect(result.current.stoppedBy).toBe(status);
    await new Promise((resolve) => setTimeout(resolve, 1300));
    expect(service.current.openFunctionLogs).toHaveBeenCalledTimes(1);
  });

  it("TriesAgainAfterAServerError", async () => {
    service.current.openFunctionLogs.mockRejectedValue(Object.assign(new Error("stream 502"), { status: 502 }));
    const { result, unmount } = renderHook(() => useLiveLogs("f1", true));

    await waitFor(() => expect(service.current.openFunctionLogs).toHaveBeenCalledTimes(2), { timeout: 3000 });
    expect(result.current.stoppedBy).toBeNull();
    unmount();
  });
});

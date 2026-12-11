import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, renderHook } from "@testing-library/react";
import { sseBody } from "@/modules/logic/function-app/test-utils/function-app-fixtures";
import type { ITenantLive } from "@/modules/logic/function-app/types/function-app.types";

const service = vi.hoisted(() => ({ openStream: vi.fn(), getLive: vi.fn(), liveStreamPath: () => "/live/stream" }));
vi.mock("@/modules/logic/function-app/services/function-be.service", () => ({ functionBeService: service }));

import { LIVE_STALL_MS, useLive } from "@/modules/logic/function-app/hooks/use-live";

const live = (state: ITenantLive["state"]): ITenantLive => ({ tenantId: "t1", at: "2026-12-11T10:00:00Z", state, pods: [], traffic: null, backlog: 0 });

/** A stream that stays open without sending anything until it is aborted (a proxy that holds the connection). */
const silentStream = (signal: AbortSignal) =>
  new ReadableStream<Uint8Array>({
    start(controller) {
      signal.addEventListener("abort", () => controller.error(new Error("aborted")));
    },
  });

describe("useLive", () => {
  beforeEach(() => {
    vi.useFakeTimers();
    service.openStream.mockReset();
    service.getLive.mockReset();
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it("StreamEnds_ReadsOnceThenOpensTheStreamAgain_NotPollingForever", async () => {
    // The service closes every live stream after 30 min; the dashboard used to fall back to polling for good.
    service.openStream.mockResolvedValueOnce(sseBody([{ event: "live", data: live("running") }])).mockResolvedValue(sseBody([{ event: "live", data: live("sleeping") }]));
    service.getLive.mockResolvedValue(null);
    const { result } = renderHook(() => useLive());
    await act(() => vi.advanceTimersByTimeAsync(10));
    expect(result.current.live?.state).toBe("running");
    expect(result.current.updatedAt).not.toBeNull();
    await act(() => vi.advanceTimersByTimeAsync(2_100));
    expect(service.openStream).toHaveBeenCalledTimes(2);
    expect(result.current.live?.state).toBe("sleeping");
  });

  it("StreamSendsNothing_IsClosedAndOpenedAgain_SoNumbersDoNotFreeze", async () => {
    service.openStream.mockImplementationOnce((_path: string, signal: AbortSignal) => Promise.resolve(silentStream(signal)));
    service.openStream.mockResolvedValue(sseBody([{ event: "live", data: live("paused") }]));
    service.getLive.mockResolvedValue(live("running"));
    const { result } = renderHook(() => useLive());
    await act(() => vi.advanceTimersByTimeAsync(LIVE_STALL_MS - 1_000));
    expect(service.openStream).toHaveBeenCalledTimes(1);
    expect(result.current.mode).toBe("streaming");
    await act(() => vi.advanceTimersByTimeAsync(4_000));
    expect(service.getLive).toHaveBeenCalled();
    expect(service.openStream).toHaveBeenCalledTimes(2);
    expect(result.current.live?.state).toBe("paused");
  });

  it("NoStream_ReadsEvery5s_AndMarksFailedReads", async () => {
    service.openStream.mockRejectedValue(new Error("502"));
    service.getLive.mockRejectedValueOnce(new Error("500")).mockResolvedValue(live("running"));
    const { result } = renderHook(() => useLive());
    await act(() => vi.advanceTimersByTimeAsync(10));
    expect(result.current.mode).toBe("polling");
    expect(result.current.failed).toBe(true);
    await act(() => vi.advanceTimersByTimeAsync(5_000));
    expect(result.current.failed).toBe(false);
    expect(result.current.live?.state).toBe("running");
  });

  it("Unmount_StopsReadsAndReconnects", async () => {
    service.openStream.mockRejectedValue(new Error("502"));
    service.getLive.mockResolvedValue(live("running"));
    const { unmount } = renderHook(() => useLive());
    await act(() => vi.advanceTimersByTimeAsync(10));
    unmount();
    const calls = service.getLive.mock.calls.length + service.openStream.mock.calls.length;
    await vi.advanceTimersByTimeAsync(120_000);
    expect(service.getLive.mock.calls.length + service.openStream.mock.calls.length).toBe(calls);
  });
});

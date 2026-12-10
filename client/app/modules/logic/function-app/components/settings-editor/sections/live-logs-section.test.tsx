import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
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

import { LiveLogsSection } from "@/modules/logic/function-app/components/settings-editor/sections/live-logs-section";

const FUNCTION_ID = "send-mail";
const ORDER_SAVED = "order saved";
const START = "Start live logs";
const STOP = "Stop live logs";

const line = (message: string, level = "info") => ({
  event: "log",
  data: { requestId: "r1", functionId: FUNCTION_ID, level, message, at: "2026-12-02T10:00:00Z", podName: "pod-a" },
});

/** A stream that stays open until the caller aborts it (like the real one while someone watches). */
const openStream = (events: { event: string; data: unknown }[], onAbort: () => void) => (_id: string, signal: AbortSignal) => {
  const first = sseBody(events).getReader();
  signal.addEventListener("abort", onAbort);
  return Promise.resolve(
    new ReadableStream<Uint8Array>({
      async pull(controller) {
        const { done, value } = await first.read();
        if (done) await new Promise<void>((resolve) => signal.addEventListener("abort", () => resolve()));
        if (done) controller.close();
        else controller.enqueue(value);
      },
    }),
  );
};

describe("LiveLogsSection", () => {
  beforeEach(() => {
    service.current = createServiceMock();
  });

  it("does not open the stream until it is turned on", () => {
    renderWithProviders(<LiveLogsSection functionId={FUNCTION_ID} />);
    expect(screen.getByText("Only while this view is open; nothing is stored.")).toBeVisible();
    expect(service.current.openFunctionLogs).not.toHaveBeenCalled();
  });

  it("shows the lines of log events, errors marked, and the dropped count", async () => {
    service.current.openFunctionLogs.mockImplementation(
      openStream([{ event: "ready", data: {} }, line(ORDER_SAVED), line("mail failed", "error"), { event: "dropped", data: { lines: 7 } }], vi.fn()),
    );
    renderWithProviders(<LiveLogsSection functionId={FUNCTION_ID} />);
    fireEvent.click(screen.getByRole("button", { name: START }));

    expect(await screen.findByText(ORDER_SAVED)).toBeVisible();
    expect(screen.getByText("mail failed").closest("[data-level]")).toHaveAttribute("data-level", "error");
    expect(screen.getAllByText("pod-a")).toHaveLength(2);
    expect(await screen.findByText(/7 lines were missed/)).toBeVisible();
    expect(service.current.openFunctionLogs).toHaveBeenCalledWith(FUNCTION_ID, expect.any(AbortSignal));
  });

  it("Clear empties the list, and turning it off closes the stream", async () => {
    const aborted = vi.fn();
    service.current.openFunctionLogs.mockImplementation(openStream([line(ORDER_SAVED)], aborted));
    renderWithProviders(<LiveLogsSection functionId={FUNCTION_ID} />);
    fireEvent.click(screen.getByRole("button", { name: START }));
    expect(await screen.findByText(ORDER_SAVED)).toBeVisible();

    fireEvent.click(screen.getByRole("button", { name: "Clear" }));
    expect(screen.queryByText(ORDER_SAVED)).toBeNull();

    fireEvent.click(screen.getByRole("button", { name: STOP }));
    await waitFor(() => expect(aborted).toHaveBeenCalled());
  });
});

import { beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, screen, waitFor } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, sseBody, workspaceFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";
import type { IAppLogLine } from "@/modules/logic/function-app/types/app-log.types";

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
const logs = vi.hoisted(() => ({ getLogs: vi.fn(), openLogStream: vi.fn() }));
vi.mock("@/modules/logic/function-app/services/app-log.service", () => ({ appLogService: logs }));
const command = vi.hoisted(() => vi.fn());
const SHOW_PANEL_TAB = vi.hoisted(() => "show-panel-tab");
vi.mock("@/modules/logic/function-app/components/workbench/extensions", () => ({
  runCommand: command,
  WORKBENCH_COMMANDS: { SHOW_PANEL_TAB },
}));

import { AppLogPanel } from "@/modules/logic/function-app/components/app-log/app-log-panel";
import { showLogs, useAppLogRequest } from "@/modules/logic/function-app/components/app-log/app-log-request";
import { useRunsUi } from "@/modules/logic/function-app/components/runs-panel/runs-store";

/** One time for the fixture lines: the order of lines with the same time is by id, never by when the file loaded. */
const NOW = new Date().toISOString();

const line = (over: Partial<IAppLogLine>): IAppLogLine => ({
  id: "x",
  at: NOW,
  kind: "log",
  level: "info",
  functionId: "orders",
  pod: "p1",
  message: "m",
  ...over,
});

const ORDER = "order created";
const WHILE_PAUSED = "while paused";

const HISTORY = [
  line({ id: "3", message: "pod started", kind: "app", functionId: "" }),
  line({ id: "2", message: "GET /api/fn/orders 401 3 ms", kind: "call", level: "warn", requestId: "r-401", data: { method: "GET", path: "/api/fn/orders", status: 401, durationMs: 3, coldStart: true } }),
  line({ id: "1", message: ORDER }),
];

const renderPanel = () =>
  renderWithProviders(
    <MemoryRouter>
      <AppLogPanel />
    </MemoryRouter>,
  );

describe("AppLogPanel", () => {
  beforeEach(() => {
    service.current = createServiceMock();
    service.current.getWorkspace.mockResolvedValue(workspaceFixture());
    service.current.getStatus.mockResolvedValue({ state: "running" });
    logs.getLogs.mockReset().mockResolvedValue({ lines: HISTORY });
    logs.openLogStream.mockReset().mockImplementation(() => new Promise(() => undefined));
    command.mockReset();
    useRunsUi.setState({ selectedRequestId: null });
  });

  it("ShowsTheLastHourOldestFirst_AndAskesForOneHour", async () => {
    renderPanel();
    expect(await screen.findByText(ORDER)).toBeTruthy();
    const first = logs.getLogs.mock.calls[0]?.[0] as { from: string; to: string; limit: number };
    expect(new Date(first.to).getTime() - new Date(first.from).getTime()).toBe(3_600_000);
    const text = document.querySelector(".wal-list")?.textContent ?? "";
    expect(text.indexOf(ORDER)).toBeLessThan(text.indexOf("pod started"));
  });

  it("ServiceEvents_ShowAsAppLines_InTheSameRange", async () => {
    service.current.getPodEvents.mockResolvedValue({
      items: [{ id: "e1", kind: "scale-up", pod: null, reason: "ScaledUp", message: "replicas 0 -> 1", count: 1, at: NOW }],
      totalCount: 1,
    });
    service.current.getAudit.mockResolvedValue({
      items: [{ id: "a1", type: "tenant.resumed", at: NOW, actor: "u1", deployId: null, source: "service", details: {} }],
      totalCount: 1,
    });
    renderPanel();
    expect(await screen.findByText("ScaledUp: replicas 0 -> 1")).toBeTruthy();
    expect(await screen.findByText("tenant resumed (a team member)")).toBeTruthy();
  });

  it("AppendsLiveLines_AndSkipsALineItAlreadyHas", async () => {
    logs.openLogStream.mockResolvedValueOnce(
      sseBody([
        { event: "ready", data: {} },
        { event: "log", data: line({ id: "p1:9", message: "live line" }) },
        { event: "log", data: { ...HISTORY[2], id: "p1:1" } },
      ]),
    );
    renderPanel();
    expect(await screen.findByText("live line")).toBeTruthy();
    expect(screen.getAllByText(ORDER)).toHaveLength(1);
  });

  it("PauseHoldsNewLines_ResumeShowsThem", async () => {
    let push: (data: IAppLogLine) => void = () => undefined;
    const encoder = new TextEncoder();
    logs.openLogStream.mockResolvedValueOnce(
      new ReadableStream<Uint8Array>({
        start(controller) {
          controller.enqueue(encoder.encode("event: ready\ndata: {}\n\n"));
          push = (data) => controller.enqueue(encoder.encode(`event: log\ndata: ${JSON.stringify(data)}\n\n`));
        },
      }),
    );
    renderPanel();
    await screen.findByText(ORDER);
    fireEvent.click(screen.getByRole("button", { name: "Pause" }));
    act(() => push(line({ id: "p1:10", message: WHILE_PAUSED })));
    await screen.findByRole("button", { name: /Resume \(1 new\)/ });
    expect(screen.queryByText(WHILE_PAUSED)).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: /Resume/ }));
    expect(await screen.findByText(WHILE_PAUSED)).toBeTruthy();
  });

  it("ClearEmptiesTheViewOnly", async () => {
    renderPanel();
    await screen.findByText(ORDER);
    fireEvent.click(screen.getByRole("button", { name: "Clear" }));
    await waitFor(() => expect(screen.queryByText(ORDER)).toBeNull());
  });

  it("Filters_AreSentToTheServiceAndTheStream", async () => {
    renderPanel();
    await screen.findByText(ORDER);
    fireEvent.change(screen.getByLabelText("Level"), { target: { value: "error" } });
    fireEvent.change(screen.getByLabelText("Kind"), { target: { value: "call" } });
    await waitFor(() => expect(logs.getLogs).toHaveBeenLastCalledWith(expect.objectContaining({ level: "error", kind: "call" })));
    expect(logs.openLogStream).toHaveBeenLastCalledWith(expect.objectContaining({ level: "error" }), expect.anything());
    fireEvent.change(screen.getByLabelText("Search text"), { target: { value: "boom" } });
    await waitFor(() => expect(logs.getLogs).toHaveBeenLastCalledWith(expect.objectContaining({ q: "boom" })), { timeout: 2000 });
  });

  it("ShowLogs_FiltersToThatFunction_OpensThePanelTab_AndAllFunctionsClearsTheFilter", async () => {
    renderPanel();
    await screen.findByText(ORDER);

    act(() => showLogs("orders"));
    await waitFor(() => expect(logs.getLogs).toHaveBeenLastCalledWith(expect.objectContaining({ functionId: "orders" })));
    expect(command).toHaveBeenCalledWith(SHOW_PANEL_TAB, "logs");
    expect(useAppLogRequest.getState().request).toBeNull();

    fireEvent.change(screen.getByLabelText("Level"), { target: { value: "error" } });
    act(() => showLogs(""));
    await waitFor(() => expect(logs.getLogs).toHaveBeenLastCalledWith(expect.objectContaining({ functionId: "", level: "" })));
  });

  it("ARequestMadeBeforeThePanelOpened_IsUsedOnce", async () => {
    showLogs("orders");
    renderPanel();

    await waitFor(() => expect(logs.getLogs).toHaveBeenLastCalledWith(expect.objectContaining({ functionId: "orders" })));
    expect(useAppLogRequest.getState().request).toBeNull();
  });

  it("ClickOnACallLine_OpensItsRun", async () => {
    renderPanel();
    fireEvent.click(await screen.findByRole("button", { name: "GET /api/fn/orders 401 3 ms" }));
    expect(useRunsUi.getState().selectedRequestId).toBe("r-401");
    expect(command).toHaveBeenCalledWith(SHOW_PANEL_TAB, "runs");
    expect(screen.getByText("(cold start)")).toBeTruthy();
  });

  it("LoadOlder_ReadsFurtherBackWithTheCursor", async () => {
    logs.getLogs.mockResolvedValueOnce({ lines: HISTORY, next: "123_abc" }).mockResolvedValueOnce({ lines: [line({ id: "0", message: "older line", at: new Date(Date.now() - 7_200_000).toISOString() })] });
    renderPanel();
    fireEvent.click(await screen.findByRole("button", { name: /Load older/ }));
    expect(await screen.findByText("older line")).toBeTruthy();
    expect(logs.getLogs).toHaveBeenLastCalledWith(expect.objectContaining({ before: "123_abc" }));
  });

  it("ShowsAnErrorWithRetry_WhenTheHistoryFails", async () => {
    logs.getLogs.mockRejectedValueOnce(new Error("down"));
    renderPanel();
    fireEvent.click(await screen.findByRole("button", { name: "Try again" }));
    expect(await screen.findByText(ORDER)).toBeTruthy();
  });

  it("SaysTheAppIsAsleep_WhenThereAreNoLines", async () => {
    logs.getLogs.mockResolvedValue({ lines: [] });
    service.current.getStatus.mockResolvedValue({ state: "sleeping" });
    renderPanel();
    expect(await screen.findByText(/The app is asleep/)).toBeTruthy();
  });

  it("StopsForGood_WhenTheStreamIsRefused", async () => {
    logs.openLogStream.mockRejectedValue(Object.assign(new Error("no"), { status: 403 }));
    renderPanel();
    expect(await screen.findByRole("alert")).toBeTruthy();
    expect(logs.openLogStream).toHaveBeenCalledTimes(1);
  });
});

import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, settingsFixture, sseBody, workspaceFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";
import type { IPodDetail, ITenantLive } from "@/modules/logic/function-app/types/function-app.types";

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
vi.mock("@/components/breadcrumb/breadcrumb", () => ({ default: () => null }));

import { DashboardPage } from "@/modules/logic/function-app/pages/dashboard-page/dashboard-page";

const plan = { plan: "subscribed" as const, maxPods: 3, size: { cpuRequest: "150m", cpuLimit: "200m", memoryRequest: "300Mi", memoryLimit: "400Mi" } };
const T9 = "2026-12-02T09:00:00Z";
const LONG_POD = "tenant-a41f9c2b-functions-7d9f8b6c5d-x7k2q-with-a-very-long-pod-name-suffix";

const live: ITenantLive = {
  tenantId: "t1",
  at: "2026-12-02T10:00:00Z",
  state: "running",
  pods: [{ name: LONG_POD, phase: "Running", ready: true, restarts: 1, cpuMillis: 120, memoryMi: 212 }],
  traffic: null,
  backlog: 0,
};

const podDetail = (patch: Partial<IPodDetail>): IPodDetail => ({ name: LONG_POD, phase: "Running", ready: true, restarts: 2, events: [], ...patch });

const renderPage = (url = "/") =>
  renderWithProviders(
    <MemoryRouter initialEntries={[url]}>
      <DashboardPage />
    </MemoryRouter>,
  );

describe("Dashboard history", () => {
  beforeEach(() => {
    service.current = createServiceMock();
    service.current.getSettings.mockResolvedValue(settingsFixture({}));
    service.current.getWorkspace.mockResolvedValue(workspaceFixture());
    service.current.getStatus.mockResolvedValue({ tenantId: "t1", state: "running", pods: { desired: 1, ready: 1 }, plan });
    service.current.openStream.mockResolvedValue(sseBody([{ event: "live", data: live }]));
  });

  it("reads 1 h by default and the picked range after a click", async () => {
    renderPage();
    await waitFor(() => expect(service.current.getPodStats).toHaveBeenCalledWith(60));
    expect(service.current.getUptime).toHaveBeenCalledWith(60);
    fireEvent.click(screen.getByRole("button", { name: "24 h" }));
    await waitFor(() => expect(service.current.getPodStats).toHaveBeenCalledWith(1440));
    expect(service.current.getUptime).toHaveBeenCalledWith(1440);
    expect(screen.getByRole("button", { name: "24 h" })).toHaveAttribute("aria-pressed", "true");
  });

  it("starts at the range of the URL", async () => {
    renderPage("/?range=7d");
    await waitFor(() => expect(service.current.getPodStats).toHaveBeenCalledWith(10080));
    expect(screen.getByRole("button", { name: "7 d" })).toHaveAttribute("aria-pressed", "true");
  });

  it("shows empty states when nothing has data", async () => {
    renderPage();
    expect(await screen.findAllByText(/No data in this range/)).toHaveLength(6);
    expect(screen.getByText("Uptime %")).toBeVisible();
  });

  it("shows a dash and the sleeping hint when uptime is not counted", async () => {
    service.current.getUptime.mockResolvedValue({ stepMinutes: 1, uptimePercent: null, upMinutes: 0, countedMinutes: 0, buckets: [{ minute: T9, upPercent: null, state: "sleeping" }] });
    renderPage();
    expect(await screen.findByText("Sleeping or paused: not counted.")).toBeVisible();
    expect((await screen.findAllByTestId("uptime-cell")).map((cell) => cell.dataset.state)).toEqual(["none"]);
  });

  it("draws one status cell per bucket: up, down, partly up, not counted", async () => {
    service.current.getUptime.mockResolvedValue({
      stepMinutes: 1,
      uptimePercent: 75,
      upMinutes: 3,
      countedMinutes: 4,
      buckets: [
        { minute: T9, upPercent: 100, state: "up" },
        { minute: "2026-12-02T09:01:00Z", upPercent: 0, state: "down" },
        { minute: "2026-12-02T09:02:00Z", upPercent: 50, state: "partial" },
        { minute: "2026-12-02T09:03:00Z", upPercent: null, state: "sleeping" },
      ],
    });
    renderPage();
    expect(await screen.findByText("75%")).toBeVisible();
    const cells = await screen.findAllByTestId("uptime-cell");
    expect(cells.map((cell) => cell.dataset.state)).toEqual(["up", "down", "partial", "none"]);
  });

  it("a failed pod chart request shows a note and retries", async () => {
    service.current.getPodStats.mockRejectedValueOnce(new Error("boom")).mockResolvedValue(null);
    renderPage();
    const retry = await screen.findAllByRole("button", { name: "Try again" });
    const before = service.current.getPodStats.mock.calls.length;
    fireEvent.click(retry[0]);
    await waitFor(() => expect(service.current.getPodStats.mock.calls.length).toBeGreaterThan(before));
  });

  it("a pod row opens the detail with last exit, events and the crash log", async () => {
    service.current.getPod.mockResolvedValue(
      podDetail({
        lastTermination: { exitCode: 137, reason: "OOMKilled", finishedAt: "2026-12-02T09:00:00Z" },
        events: [{ reason: "BackOff", message: "restarting", type: "Warning", at: "2026-12-02T09:01:00Z" }],
        crashLog: ["line one", "line two"],
      }),
    );
    renderPage();
    fireEvent.click(await screen.findByRole("button", { name: `Open details of pod ${LONG_POD}` }));
    expect(await screen.findByText(/Code 137 · OOMKilled/)).toBeVisible();
    expect(screen.getByText("BackOff: restarting")).toBeVisible();
    expect(screen.getByTestId("crash-log")).toHaveTextContent("line one");
    expect(screen.getByRole("button", { name: "Copy" })).toBeVisible();
    expect(service.current.getPod).toHaveBeenCalledWith(LONG_POD);
  });

  it("a crash log the service may not read says so in plain words", async () => {
    service.current.getPod.mockResolvedValue(podDetail({ crashLogError: "FORBIDDEN" }));
    renderPage();
    fireEvent.click(await screen.findByRole("button", { name: `Open details of pod ${LONG_POD}` }));
    expect(await screen.findByText("Crash log needs cluster permission (DevOps)")).toBeVisible();
    expect(screen.queryByTestId("crash-log")).toBeNull();
  });

  it("a crash log that is unavailable says so", async () => {
    service.current.getPod.mockResolvedValue(podDetail({ crashLogError: "UNAVAILABLE" }));
    renderPage();
    fireEvent.click(await screen.findByRole("button", { name: `Open details of pod ${LONG_POD}` }));
    expect(await screen.findByText("Crash log not available")).toBeVisible();
  });

  it("a pod that is gone shows a note", async () => {
    service.current.getPod.mockRejectedValue(new Error("404"));
    renderPage();
    fireEvent.click(await screen.findByRole("button", { name: `Open details of pod ${LONG_POD}` }));
    expect(await screen.findByText(/could not be loaded. It may be gone/)).toBeVisible();
  });
});

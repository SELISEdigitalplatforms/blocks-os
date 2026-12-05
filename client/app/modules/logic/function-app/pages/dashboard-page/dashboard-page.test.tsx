import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, settingsFixture, sseBody, workspaceFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";
import type { ITenantLive } from "@/modules/logic/function-app/types/function-app.types";
import { functionLoad, podUsage } from "@/modules/logic/function-app/utils/dashboard";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
    return service.current;
  },
}));
vi.mock("@/components/breadcrumb/breadcrumb", () => ({ default: () => null }));

import { DashboardPage } from "@/modules/logic/function-app/pages/dashboard-page/dashboard-page";

const plan = { plan: "subscribed" as const, maxPods: 3, size: { cpuRequest: "150m", cpuLimit: "200m", memoryRequest: "300Mi", memoryLimit: "400Mi" } };

const live = (patch: Partial<ITenantLive>): ITenantLive => ({
  tenantId: "t1",
  at: "2026-12-02T10:00:00Z",
  state: "running",
  pods: [{ name: "p1", phase: "Running", ready: true, restarts: 1, cpuMillis: 120, memoryMi: 212, startedAt: "2026-12-02T04:00:00Z", nodeVersion: "26.14.0" }],
  traffic: { requestsPerSecond: 38, p50Ms: 12, p95Ms: 44, errorPercent: 0.4, coldStarts: 0, windowSeconds: 60 },
  backlog: 3,
  ...patch,
});

const renderPage = () =>
  renderWithProviders(
    <MemoryRouter>
      <DashboardPage />
    </MemoryRouter>,
  );

describe("DashboardPage", () => {
  beforeEach(() => {
    service.current = createServiceMock();
    service.current.getSettings.mockResolvedValue(settingsFixture({ deployedCommitId: "a41f9c2bbb" }));
    service.current.getWorkspace.mockResolvedValue(workspaceFixture());
    service.current.getStatus.mockResolvedValue({ tenantId: "t1", state: "running", pods: { desired: 1, ready: 1 }, plan });
  });

  it("shows the live numbers from the stream", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "live", data: live({}) }]));
    renderPage();
    expect(await screen.findByText("38/s")).toBeVisible();
    expect(screen.getByText("60%")).toBeVisible();
    expect(screen.getByText("44 ms")).toBeVisible();
    expect(screen.getByRole("button", { name: "Pause" })).toBeVisible();
  });

  it("shows Uptime where the instances card was", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "live", data: live({}) }]));
    renderPage();
    expect(await screen.findByText("Uptime")).toBeVisible();
    expect(screen.getByText("1 restart")).toBeVisible();
  });

  it("shows the Node version of each pod, and a dash when the service did not send one", async () => {
    const pods = [
      { name: "p1", phase: "Running", ready: true, restarts: 0, cpuMillis: 10, memoryMi: 20, nodeVersion: "26.14.0" },
      { name: "p2", phase: "Running", ready: true, restarts: 0, cpuMillis: 10, memoryMi: 20 },
    ];
    service.current.openStream.mockResolvedValue(sseBody([{ event: "live", data: live({ pods }) }]));
    renderPage();
    expect(await screen.findByText("Node 26.14.0")).toBeVisible();
    const second = screen.getByText("p2").closest("li") as HTMLElement;
    expect(second).toHaveTextContent("—");
  });

  it("a status that cannot be read shows the load error with Try again", async () => {
    service.current.getStatus.mockRejectedValue(new Error("status 500"));
    service.current.openStream.mockRejectedValue(new Error("stream 502"));
    service.current.getLive.mockRejectedValue(new Error("live 500"));
    renderPage();
    expect(await screen.findByText("The dashboard could not be loaded")).toBeVisible();
    expect(screen.getByRole("button", { name: "Try again" })).toBeVisible();
  });

  it("a paused tenant says what pause does and resumes on request", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "live", data: live({ state: "paused", pods: [], traffic: null, backlog: 41 }) }]));
    service.current.resume.mockResolvedValue(undefined);
    renderPage();
    expect(await screen.findByText(/HTTP calls get 503/)).toBeVisible();
    fireEvent.click(screen.getByRole("button", { name: "Resume" }));
    await waitFor(() => expect(service.current.resume).toHaveBeenCalled());
    expect(screen.getByText("Updates paused")).toBeVisible();
  });

  it("falls back to reading the live view when the stream cannot be opened", async () => {
    service.current.openStream.mockRejectedValue(new Error("stream 502"));
    service.current.getLive.mockResolvedValue(live({ state: "sleeping", pods: [] }));
    renderPage();
    expect(await screen.findByText(/Sleeping. On the Free plan/)).toBeVisible();
    expect(service.current.getLive).toHaveBeenCalled();
  });
});

describe("dashboard numbers", () => {
  it("CPU is measured against the plan's limit for every running pod", () => {
    expect(podUsage(live({}), plan).cpuPercent).toBe(60);
    expect(podUsage(live({ pods: [] }), plan).cpuPercent).toBeNull();
  });

  it("a function without calls has no latency or error share (not 0%)", () => {
    expect(functionLoad([], 30)).toEqual({ perMinute: 0, p95Ms: null, errorPercent: null });
  });
});

import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor, within } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, settingsFixture, sseBody, workspaceFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";
import type { IDeployEntry, ITenantLive } from "@/modules/logic/function-app/types/function-app.types";
import { podUsage } from "@/modules/logic/function-app/utils/dashboard";
import { FnServiceError } from "@/modules/logic/function-app/services/fn-service.client";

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
const toasts = vi.hoisted(() => ({ error: vi.fn(), success: vi.fn() }));
vi.mock("@/hooks/use-toast", async (original) => ({ ...(await original<object>()), showErrorToast: toasts.error, showSuccessToast: toasts.success }));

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

const deploy = (patch: Partial<IDeployEntry>): IDeployEntry => ({
  deployId: "d1",
  tenantId: "t1",
  kind: "deploy",
  commitId: "a41f9c2bbb",
  buildId: "b1",
  requestedBy: "u1",
  requestedAt: "2026-12-02T08:00:00Z",
  status: "succeeded",
  stage: "done",
  errorCode: null,
  finishedAt: "2026-12-02T08:02:00Z",
  nodeVersion: "26.1.0",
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
    toasts.error.mockClear();
    toasts.success.mockClear();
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

  it("says whether the platform has a Blocks API for ctx.blocks", async () => {
    service.current.getStatus.mockResolvedValue({ tenantId: "t1", state: "running", pods: { desired: 1, ready: 1 }, plan, blocksApi: false });
    const first = renderPage();
    expect(await screen.findByText(/Blocks API: not set/)).toBeVisible();
    first.unmount();
    service.current.getStatus.mockResolvedValue({ tenantId: "t1", state: "running", pods: { desired: 1, ready: 1 }, plan, blocksApi: true });
    renderPage();
    expect(await screen.findByText(/Blocks API: set/)).toBeVisible();
  });

  it("shows Uptime where the instances card was", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "live", data: live({}) }]));
    renderPage();
    expect(await screen.findByText("Uptime")).toBeVisible();
    expect(screen.getByText("1 restart")).toBeVisible();
  });

  it("shows each instance as Instance N with its Node version, and a dash when the service did not send one", async () => {
    const pods = [
      { name: "p1", phase: "Running", ready: true, restarts: 0, cpuMillis: 10, memoryMi: 20, nodeVersion: "26.14.0" },
      { name: "p2", phase: "Running", ready: true, restarts: 0, cpuMillis: 10, memoryMi: 20 },
    ];
    service.current.openStream.mockResolvedValue(sseBody([{ event: "live", data: live({ pods }) }]));
    renderPage();
    expect(await screen.findByText("Node 26.14.0")).toBeVisible();
    const second = screen.getByText("Instance 2").closest("li") as HTMLElement;
    expect(screen.queryByText("p2")).toBeNull();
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

  it("a pause by an admin says so, with the time", async () => {
    const pause = { by: "owner" as const, at: "2026-12-02T09:30:00Z" };
    service.current.openStream.mockResolvedValue(sseBody([{ event: "live", data: live({ state: "paused", pods: [], traffic: null, backlog: 0, pause }) }]));
    renderPage();
    expect(await screen.findByText(/Paused by an admin · /)).toBeVisible();
    expect(screen.getByRole("button", { name: "Resume" })).toBeVisible();
  });

  it.each([
    ["ipc_violation", "the code broke a platform rule"],
    ["fetch_blocked_repeat", "repeated calls to blocked addresses"],
    ["monitor_forged", "the app sent false monitoring data"],
  ] as const)("an automatic pause for %s names the reason in plain words", async (reason, text) => {
    const pause = { by: "platform" as const, reason, at: "2026-12-02T09:30:00Z" };
    service.current.openStream.mockResolvedValue(sseBody([{ event: "live", data: live({ state: "paused", pods: [], traffic: null, backlog: 0, pause }) }]));
    renderPage();
    expect(await screen.findByText((content) => content.includes(`Paused automatically: ${text}`))).toBeVisible();
  });

  it("an automatic pause with a reason this version does not know still says it was automatic", async () => {
    const pause = { by: "platform" as const, reason: "something_new" as never };
    service.current.openStream.mockResolvedValue(sseBody([{ event: "live", data: live({ state: "paused", pods: [], traffic: null, backlog: 0, pause }) }]));
    renderPage();
    expect(await screen.findByText("Paused automatically")).toBeVisible();
  });

  it("a switch sends only its own field, so the other switch is not overwritten", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "live", data: live({}) }]));
    service.current.updateSettings.mockResolvedValue(settingsFixture({ webSocketsEnabled: false }));
    renderPage();
    fireEvent.click(await screen.findByRole("switch", { name: "WebSockets" }));
    await waitFor(() => expect(service.current.updateSettings).toHaveBeenCalledWith({ webSocketsEnabled: false }));
    expect(screen.getByText("Off: WebSocket connections are refused and open ones are closed.")).toBeVisible();
    expect(await screen.findByRole("switch", { name: "WebSockets" })).not.toBeChecked();
    expect(screen.getByRole("switch", { name: "Workflow function steps" })).toBeChecked();
  });

  it("shows the Node version of each deploy", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "live", data: live({}) }]));
    service.current.getDeploys.mockResolvedValue({ items: [deploy({ nodeVersion: "26.1.0" }), deploy({ deployId: "d0", nodeVersion: null })], totalCount: 2 });
    renderPage();
    const row = (await screen.findAllByText("Node 26.1.0")).find((node) => node.closest("li")?.textContent?.includes("succeeded")) as HTMLElement;
    expect(row).toBeVisible();
  });

  it("Roll back asks first, then starts the rollback", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "live", data: live({}) }]));
    service.current.getSettings.mockResolvedValue(settingsFixture({ deployedCommitId: "a41f9c2bbb", previousCommitId: "b52e0d3ccc" }));
    service.current.getDeploys.mockResolvedValue({ items: [deploy({})], totalCount: 1 });
    service.current.rollback.mockResolvedValue(deploy({ kind: "rollback" }));
    renderPage();
    fireEvent.click(await screen.findByRole("button", { name: "Roll back" }));
    const dialog = await screen.findByRole("dialog");
    expect(service.current.rollback).not.toHaveBeenCalled();
    fireEvent.click(within(dialog).getByRole("button", { name: "Roll back" }));
    await waitFor(() => expect(service.current.rollback).toHaveBeenCalledTimes(1));
  });

  it("A rollback the workflow step guard refuses shows the workflow and step it would break", async () => {
    const text = "Published workflows call functions this version removes: Send invoice (step Charge) -> checkout. Keep those functions (same ids), or change the workflows first.";
    service.current.openStream.mockResolvedValue(sseBody([{ event: "live", data: live({}) }]));
    service.current.getSettings.mockResolvedValue(settingsFixture({ deployedCommitId: "a41f9c2bbb", previousCommitId: "b52e0d3ccc" }));
    service.current.getDeploys.mockResolvedValue({ items: [deploy({})], totalCount: 1 });
    service.current.rollback.mockRejectedValue(new FnServiceError(409, "FN_DEPLOY_FUNCTION_IN_USE", text, "Keep the functions (and their ids), or change those workflows first."));
    renderPage();
    fireEvent.click(await screen.findByRole("button", { name: "Roll back" }));
    fireEvent.click(within(await screen.findByRole("dialog")).getByRole("button", { name: "Roll back" }));

    await waitFor(() => expect(toasts.error).toHaveBeenCalledWith({ errors: text }));
    expect(toasts.success).not.toHaveBeenCalled();
  });

  it("A rollback started here is followed and its live commit recorded in OS when it succeeds", async () => {
    const previous = "b52e0d3ccc";
    service.current.openStream.mockImplementation((path: string) =>
      Promise.resolve(
        path === "/deploys/r1/events"
          ? sseBody([{ event: "stage", data: { deployId: "r1", tenantId: "t1", kind: "rollback", commitId: previous, status: "succeeded", stage: "done", createdAt: "", updatedAt: "", warnings: [] } }])
          : sseBody([{ event: "live", data: live({}) }]),
      ),
    );
    service.current.getSettings.mockResolvedValue(settingsFixture({ deployedCommitId: "a41f9c2bbb", previousCommitId: previous, liveDeployId: "d3" }));
    service.current.getDeploys.mockResolvedValue({ items: [deploy({ deployId: "d3" })], totalCount: 1 });
    service.current.rollback.mockResolvedValue(deploy({ deployId: "r1", kind: "rollback", status: "queued" }));
    renderPage();
    fireEvent.click(await screen.findByRole("button", { name: "Roll back" }));
    fireEvent.click(within(await screen.findByRole("dialog")).getByRole("button", { name: "Roll back" }));

    await waitFor(() => expect(service.current.recordLive).toHaveBeenCalledWith({ deployId: "r1", kind: "rollback", commitId: previous, lockfile: null }));
  });

  it("A succeeded deploy OS has not recorded (its console closed early) is recorded from here", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "live", data: live({}) }]));
    service.current.getSettings.mockResolvedValue(settingsFixture({ liveDeployId: "d6" }));
    service.current.getDeploys.mockResolvedValue({ items: [deploy({ deployId: "d7", commitId: "c7" }), deploy({ deployId: "d6" })], totalCount: 2 });
    renderPage();

    await waitFor(() => expect(service.current.recordLive).toHaveBeenCalledWith({ deployId: "d7", kind: "deploy", commitId: "c7", lockfile: null }));
  });

  it("Nothing is recorded again when the newest succeeded deploy is the recorded one", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "live", data: live({}) }]));
    service.current.getSettings.mockResolvedValue(settingsFixture({ liveDeployId: "d8" }));
    service.current.getDeploys.mockResolvedValue({ items: [deploy({ deployId: "d9", status: "failed" }), deploy({ deployId: "d8" })], totalCount: 2 });
    renderPage();

    expect(await screen.findByText("failed")).toBeVisible();
    expect(service.current.recordLive).not.toHaveBeenCalled();
  });

  it("Roll back is not offered without a previous version", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "live", data: live({}) }]));
    service.current.getDeploys.mockResolvedValue({ items: [deploy({})], totalCount: 1 });
    renderPage();
    expect(await screen.findByText("Node 26.1.0")).toBeVisible();
    expect(screen.queryByRole("button", { name: "Roll back" })).toBeNull();
  });

  it("Roll back is not offered while a deploy is running", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "live", data: live({}) }]));
    service.current.getSettings.mockResolvedValue(settingsFixture({ previousCommitId: "b52e0d3ccc" }));
    service.current.getDeploys.mockResolvedValue({ items: [deploy({ deployId: "d2", status: "running", nodeVersion: null }), deploy({})], totalCount: 2 });
    renderPage();
    expect(await screen.findByText("running")).toBeVisible();
    expect(screen.queryByRole("button", { name: "Roll back" })).toBeNull();
  });

  const totals = (count: number, errors: number, p50Ms: number, p95Ms: number) => ({ count, errors, coldStarts: 0, avgMs: 12, maxMs: 300, p50Ms, p95Ms });

  it("Range numbers: runs, success rate, failed runs and p50/p95 of the range, per function most runs first", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "live", data: live({}) }]));
    service.current.getStatsSummary.mockResolvedValue({
      from: "",
      to: "",
      total: totals(1200, 6, 25, 250),
      functions: [{ functionId: "orders", ...totals(1000, 1, 25, 100) }, { functionId: "mail", ...totals(200, 5, 50, 250) }],
    });
    renderPage();
    expect(within(await screen.findByTestId("kpi-runs")).getByText("1,200")).toBeVisible();
    expect(within(screen.getByTestId("kpi-success")).getByText("99.5%")).toBeVisible();
    expect(within(screen.getByTestId("kpi-errors")).getByText("6")).toBeVisible();
    expect(within(screen.getByTestId("kpi-p95")).getByText("250 ms")).toBeVisible();
    const rows = screen.getAllByRole("button", { name: /Open the details of/ });
    expect(rows.map((row) => row.textContent)).toEqual(["orders", "mail"]);
  });

  it("A function row opens its detail with its latest runs", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "live", data: live({}) }]));
    service.current.getStatsSummary.mockResolvedValue({ from: "", to: "", total: totals(5, 0, 10, 10), functions: [{ functionId: "orders", ...totals(5, 0, 10, 10) }] });
    renderPage();
    fireEvent.click(await screen.findByRole("button", { name: "Open the details of orders" }));
    const sheet = await screen.findByRole("dialog");
    expect(within(sheet).getByText("Latest runs")).toBeVisible();
    await waitFor(() => expect(service.current.getRuns).toHaveBeenCalledWith(expect.objectContaining({ functionId: "orders" })));
    expect(within(sheet).getByRole("link", { name: "Open the function" })).toBeVisible();
  });

  it("An older service without the summary route: totals from the minute stats, no per-function rows", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "live", data: live({}) }]));
    service.current.getStatsSummary.mockRejectedValue(new FnServiceError(404, "FN_NOT_FOUND", "not found"));
    service.current.getStats.mockResolvedValue([
      { minute: "2026-12-02T09:59:00Z", count: 7, errors: 1, coldStarts: 0, avgMs: 10, maxMs: 10, p50Ms: 10, p95Ms: 25, bytesIn: 0, bytesOut: 0, logsDropped: 0 },
    ]);
    renderPage();
    expect(within(await screen.findByTestId("kpi-runs")).getByText("7")).toBeVisible();
    expect(screen.getByText(/Numbers per function are not available yet/)).toBeVisible();
  });

  it("No calls in the last minute: p95 and errors show a dash, not 0 ms / 0%", async () => {
    service.current.openStream.mockResolvedValue(
      sseBody([{ event: "live", data: live({ traffic: { requestsPerSecond: 0, p50Ms: 0, p95Ms: 0, errorPercent: 0, coldStarts: 0, windowSeconds: 60 } }) }]),
    );
    renderPage();
    expect(await screen.findByText("0/s")).toBeVisible();
    expect(screen.queryByText("0 ms")).toBeNull();
    expect(screen.getAllByText("no calls in the last minute").length).toBeGreaterThan(0);
  });

  it("Events never show a raw user id: another user is 'a team member'", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "live", data: live({}) }]));
    service.current.getAudit.mockResolvedValue({
      items: [{ id: "a1", type: "settings.changed", at: "2026-12-02T09:00:00Z", actor: "blocks|9f1c2d", deployId: null, source: "os", details: {} }],
      totalCount: 1,
    });
    renderPage();
    expect(await screen.findByText("settings.changed · a team member")).toBeVisible();
    expect(screen.queryByText(/blocks\|9f1c2d/)).toBeNull();
  });

  it("30 days: reads the daily summary for the older days and caps instance charts at 7 days", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "live", data: live({}) }]));
    renderWithProviders(
      <MemoryRouter initialEntries={["/?range=30d"]}>
        <DashboardPage />
      </MemoryRouter>,
    );
    expect(await screen.findByText("Runs per day (UTC)")).toBeVisible();
    await waitFor(() => expect(service.current.getDailyStats).toHaveBeenCalled());
    expect(service.current.getPodStats).toHaveBeenCalledWith(10080);
    expect(service.current.getUptime).toHaveBeenCalledWith(10080);
  });

  it("Pause reads the monitor numbers again at once", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "live", data: live({}) }]));
    service.current.pause.mockResolvedValue(undefined);
    renderPage();
    fireEvent.click(await screen.findByRole("button", { name: "Pause" }));
    await waitFor(() => expect(service.current.pause).toHaveBeenCalled());
    await waitFor(() => expect(service.current.getUptime.mock.calls.length).toBeGreaterThan(1));
  });

  it("Refresh reads the numbers again and shows when they were updated", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "live", data: live({}) }]));
    renderPage();
    expect(await screen.findByText(/^Updated \d/)).toBeVisible();
    const before = service.current.getStats.mock.calls.length;
    fireEvent.click(screen.getByRole("button", { name: "Refresh" }));
    await waitFor(() => expect(service.current.getStats.mock.calls.length).toBeGreaterThan(before));
  });

  it("falls back to reading the live view when the stream cannot be opened", async () => {
    service.current.openStream.mockRejectedValue(new Error("stream 502"));
    service.current.getLive.mockResolvedValue(live({ state: "sleeping", pods: [] }));
    renderPage();
    expect(await screen.findByText(/Sleeping. Your functions stop after a while/)).toBeVisible();
    expect(service.current.getLive).toHaveBeenCalled();
  });
});

describe("dashboard numbers", () => {
  it("CPU is measured against the plan's limit for every running pod", () => {
    expect(podUsage(live({}), plan).cpuPercent).toBe(60);
    expect(podUsage(live({ pods: [] }), plan).cpuPercent).toBeNull();
  });

});

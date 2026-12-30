import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, within } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, settingsFixture, sseBody, workspaceFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";
import type { IDeployEntry, IDeployRecord } from "@/modules/logic/function-app/types/function-app.types";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
    return service.current;
  },
}));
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

import { registerCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";
import { DeployDialogHost } from "@/modules/logic/function-app/components/deploy-dialog/deploy-dialog";
import { DeployStatusItem } from "@/modules/logic/function-app/components/deploy-dialog/deploy-status-item";
import { useDeployDialog } from "@/modules/logic/function-app/components/deploy-dialog/deploy-store";
import { FunctionsHeader } from "@/modules/logic/function-app/components/functions-header/functions-header";
import { DeploysCard } from "@/modules/logic/function-app/pages/dashboard-page/deploys-card";

const PANEL = "deploy-steps-panel";
const C13 = "c13aaaaaaa";

const entry = (patch: Partial<IDeployEntry>): IDeployEntry => ({
  deployId: "d1",
  tenantId: "t1",
  kind: "deploy",
  commitId: C13,
  buildId: "b1",
  requestedBy: null,
  requestedAt: "2026-12-10T10:00:00Z",
  status: "running",
  stage: "building",
  errorCode: null,
  finishedAt: null,
  ...patch,
});

const record = (patch: Partial<IDeployRecord>): IDeployRecord => ({
  deployId: "d1",
  tenantId: "t1",
  kind: "deploy",
  commitId: C13,
  status: "running",
  stage: "building",
  createdAt: new Date().toISOString(),
  updatedAt: new Date().toISOString(),
  warnings: [],
  ...patch,
});

const failedRecord = record({
  status: "failed",
  stage: "done",
  report: {
    buildId: "b",
    status: "failed",
    stage: "sca",
    hash: "",
    durationsMs: {},
    errors: [{ code: "FN_SCA_VULN_HIGH", where: "axios@1.6.0", message: "axios 1.6.0 has a known high-risk issue.", fix: "update axios to 1.7.4" }],
    warnings: [],
  },
});

const answerList = (...items: IDeployEntry[]) => service.current.getDeploys.mockResolvedValue({ items, totalCount: items.length });

const renderAll = (ui: React.ReactElement) =>
  renderWithProviders(
    <MemoryRouter>
      {ui}
      <DeployDialogHost />
    </MemoryRouter>,
  );

describe("Deploy steps stay reachable", () => {
  beforeEach(() => {
    useDeployDialog.getState().close();
    service.current = createServiceMock();
    service.current.getSettings.mockResolvedValue(settingsFixture());
    service.current.getWorkspace.mockResolvedValue(workspaceFixture());
    service.current.getHistory.mockResolvedValue({ items: [], totalCount: 0 });
    service.current.getDeploy.mockResolvedValue(record({ stage: "rolling-out", report: { buildId: "b", status: "passed", stage: "image", hash: "", durationsMs: {}, errors: [], warnings: [] } }));
    service.current.openStream.mockResolvedValue(sseBody([{ event: "stage", data: record({ stage: "rolling-out" }) }]));
  });

  it("Header_DeployRunning_ShowsStepOfTotal_AndOpensTheStepsPanelNotANewDeploy", async () => {
    answerList(entry({}));
    renderAll(<FunctionsHeader />);

    const button = await screen.findByRole("button", { name: /Show the deploy steps/ });
    expect(await screen.findByText(/Deploying .* · 9\/9/)).toBeVisible();
    expect(button).toHaveAttribute("title", expect.stringContaining("Switch traffic"));

    fireEvent.click(button);
    const panel = await screen.findByTestId(PANEL);
    expect(within(panel).getByText("Checks")).toBeVisible();
    expect(within(panel).getByText("Bundle and package check")).toBeVisible();
    expect(within(panel).getAllByRole("listitem")).toHaveLength(5);
    expect(service.current.deploy).not.toHaveBeenCalled();
    expect(useDeployDialog.getState().request).toBeNull();

    fireEvent.click(within(panel).getByRole("button", { name: "Open full view" }));
    expect(useDeployDialog.getState().request?.deployId).toBe("d1");
    expect(await screen.findByText("Steps")).toBeVisible();
  });

  it("Header_DeployJustEnded_ShowsResultBadge_AndPanelShowsTheFailingProblem", async () => {
    answerList(entry({ status: "failed", stage: "done", finishedAt: new Date().toISOString() }));
    service.current.getDeploy.mockResolvedValue(failedRecord);
    service.current.openStream.mockResolvedValue(sseBody([{ event: "stage", data: failedRecord }]));
    renderAll(<FunctionsHeader />);

    fireEvent.click(await screen.findByRole("button", { name: /failed at Package check — show steps/ }));
    const panel = await screen.findByTestId(PANEL);
    expect(await within(panel).findByText(/axios 1.6.0 has a known high-risk issue/)).toBeVisible();
    expect(within(panel).getByText(/update axios to 1.7.4/)).toBeVisible();
  });

  it("Header_DeployJustEnded_DeployStaysEnabledAndStartsTheDeployFlow", async () => {
    const run = vi.fn();
    const remove = registerCommand(WORKBENCH_COMMANDS.DEPLOY, run);
    try {
      service.current.getWorkspace.mockResolvedValue(workspaceFixture({ headCommitId: "c2bbbbbbbb" }));
      service.current.getSettings.mockResolvedValue(settingsFixture({ deployedCommitId: C13 }));
      answerList(entry({ status: "succeeded", stage: "done", finishedAt: new Date().toISOString() }));
      renderAll(<FunctionsHeader />);

      expect(await screen.findByRole("button", { name: /is live — show steps/ })).toBeVisible();
      const deploy = screen.getByRole("button", { name: "Deploy" });
      await vi.waitFor(() => expect(deploy).toBeEnabled());
      fireEvent.click(deploy);
      expect(run).toHaveBeenCalledTimes(1);
    } finally {
      remove();
    }
  });

  it("Header_ResultBadge_GoesAwayAfter2Minutes_DeployStays", async () => {
    answerList(entry({ status: "succeeded", stage: "done", finishedAt: new Date(Date.now() - 119_000).toISOString() }));
    renderAll(<FunctionsHeader />);

    expect(await screen.findByRole("button", { name: /is live — show steps/ })).toBeVisible();
    await vi.waitFor(() => expect(screen.queryByRole("button", { name: /show steps/ })).toBeNull(), { timeout: 4_000 });
    expect(screen.getByRole("button", { name: "Deploy" })).toBeVisible();
  });

  it("StatusBar_DeployRunning_ShowsStepAndOpensThePanel", async () => {
    answerList(entry({}));
    renderAll(<DeployStatusItem />);

    fireEvent.click(await screen.findByRole("button", { name: /Deploying .* · Switch traffic · 9\/9/ }));
    expect(await screen.findByTestId(PANEL)).toBeVisible();
  });

  it("StatusBar_DeployJustFailed_ShowsFailedAtTheStep", async () => {
    answerList(entry({ status: "failed", stage: "done", finishedAt: new Date().toISOString() }));
    service.current.getDeploy.mockResolvedValue(failedRecord);
    renderAll(<DeployStatusItem />);

    expect(await screen.findByRole("button", { name: /failed at Package check/ })).toBeVisible();
  });

  it("StatusBar_OldDeploy_ShowsNothing", async () => {
    answerList(entry({ status: "succeeded", stage: "done", finishedAt: "2026-12-10T10:00:00Z" }));
    renderAll(<DeployStatusItem />);
    await vi.waitFor(() => expect(service.current.getDeploys).toHaveBeenCalled());
    expect(screen.queryByRole("button")).toBeNull();
  });

  it("Dashboard_FailedDeploy_OpensItsStepsWithProblemsAndFix_WithoutRecordingIt", async () => {
    answerList(entry({ status: "failed", stage: "done" }));
    service.current.getDeploy.mockResolvedValue(failedRecord);
    service.current.openStream.mockResolvedValue(sseBody([{ event: "stage", data: failedRecord }]));
    renderAll(<DeploysCard />);

    fireEvent.click(await screen.findByRole("button", { name: /Steps/ }));
    expect(await screen.findByText("Deploy failed")).toBeVisible();
    expect(await screen.findByText(/axios 1.6.0 has a known high-risk issue/)).toBeVisible();
    expect(screen.getByText(/update axios to 1.7.4/)).toBeVisible();
    expect(service.current.recordLive).not.toHaveBeenCalled();
  });

  it("Dashboard_SucceededPastDeploy_OpensReadOnly_NothingIsRecordedAgain", async () => {
    answerList(entry({ status: "succeeded", stage: "done" }));
    // OS already recorded it as live (the card's own catch-up stays quiet).
    service.current.getSettings.mockResolvedValue(settingsFixture({ liveDeployId: "d1" }));
    const done = record({ status: "succeeded", stage: "done" });
    service.current.getDeploy.mockResolvedValue(done);
    service.current.openStream.mockResolvedValue(sseBody([{ event: "stage", data: done }]));
    renderAll(<DeploysCard />);

    fireEvent.click(await screen.findByRole("button", { name: /Steps/ }));
    expect(await screen.findByText(/is live/)).toBeVisible();
    expect(service.current.recordLive).not.toHaveBeenCalled();
  });

  it("Dashboard_TrimmedDeploy_SaysReportRemoved_InTheRowAndInItsSteps_WithoutRecordingIt", async () => {
    answerList(entry({ status: "succeeded", stage: "done", trimmed: true, canRollback: false }));
    service.current.getSettings.mockResolvedValue(settingsFixture({ liveDeployId: "d1" }));
    const summary = record({ status: "succeeded", stage: "done", trimmed: true });
    service.current.getDeploy.mockResolvedValue(summary);
    service.current.openStream.mockResolvedValue(sseBody([{ event: "stage", data: summary }]));
    renderAll(<DeploysCard />);

    expect(await screen.findByText("Report removed (older than the last 10)")).toBeVisible();
    fireEvent.click(screen.getByRole("button", { name: /Steps/ }));
    expect(await screen.findByTestId("report-removed")).toBeVisible();
    // The dialog that follows the deploy shows the note and no steps (the card and this test each mount a host; the other one has no record).
    const dialog = screen.getByTestId("report-removed").closest('[role="dialog"]') as HTMLElement;
    expect(within(dialog).queryByText("Code check")).toBeNull();
    expect(service.current.recordLive).not.toHaveBeenCalled();
  });

  it("Dashboard_PreviousVersionTrimmed_RollbackIsDisabled_WithTheReason", async () => {
    const previous = "b52e0d3ccc";
    service.current.getSettings.mockResolvedValue(settingsFixture({ deployedCommitId: C13, previousCommitId: previous, liveDeployId: "d2" }));
    answerList(
      entry({ deployId: "d2", status: "succeeded", stage: "done" }),
      entry({ deployId: "d1", commitId: previous, status: "succeeded", stage: "done", trimmed: true, canRollback: false }),
    );
    renderAll(<DeploysCard />);

    const button = await screen.findByRole("button", { name: "Roll back" });
    expect(button).toBeDisabled();
    expect(button).toHaveAttribute("title", "Only the last 10 deploys can be rolled back to.");
  });

  it("Dashboard_PreviousVersionKept_RollbackStaysEnabled", async () => {
    const previous = "b52e0d3ccc";
    service.current.getSettings.mockResolvedValue(settingsFixture({ deployedCommitId: C13, previousCommitId: previous, liveDeployId: "d2" }));
    answerList(entry({ deployId: "d2", status: "succeeded", stage: "done" }), entry({ deployId: "d1", commitId: previous, status: "succeeded", stage: "done" }));
    renderAll(<DeploysCard />);

    expect(await screen.findByRole("button", { name: "Roll back" })).toBeEnabled();
  });
});

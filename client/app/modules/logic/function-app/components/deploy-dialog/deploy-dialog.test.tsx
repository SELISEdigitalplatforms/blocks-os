import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor, within } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, settingsFixture, sseBody, workspaceFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";
import type { IDeployRecord, IWorkspaceCommit } from "@/modules/logic/function-app/types/function-app.types";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
const scm = vi.hoisted(() => ({ getDiffSummary: vi.fn(), getDiff: vi.fn(), getConfigStatus: vi.fn() }));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
    return service.current;
  },
}));
vi.mock("@/modules/logic/function-app/components/scm/scm.service", () => ({ scmService: scm }));

import { DeployDialog } from "@/modules/logic/function-app/components/deploy-dialog/deploy-dialog";

const C13 = "c13aaaaaaa";
const C12 = "c12aaaaaaa";
const DEPLOY_V13 = "Deploy v13";

const version = (id: string, message: string, parentId: string | null): IWorkspaceCommit => ({
  id,
  parentId,
  mergeBaseId: null,
  authorId: "u1",
  authorEmail: "nadia@example.com",
  message,
  createdAt: new Date().toISOString(),
  fileCount: 2,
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

const renderDialog = (props: Partial<Parameters<typeof DeployDialog>[0]> = {}) =>
  renderWithProviders(
    <MemoryRouter>
      <DeployDialog onClose={vi.fn()} {...props} />
    </MemoryRouter>,
  );

describe("DeployDialog", () => {
  beforeEach(() => {
    Object.values(scm).forEach((fn) => fn.mockReset());
    service.current = createServiceMock();
    service.current.getHistory.mockResolvedValue({
      items: [version(C13, "Validate order input", C12), version(C12, "Add stripe webhook", null)],
      totalCount: 13,
    });
    service.current.getSettings.mockResolvedValue(settingsFixture({ deployedCommitId: C12 }));
    service.current.getWorkspace.mockResolvedValue(workspaceFixture());
    service.current.deploy.mockResolvedValue({ deployId: "d1" });
    scm.getDiffSummary.mockResolvedValue([
      { path: "functions/orders/create-order.ts", status: "modified" },
      { path: "middleware/auth/check-plan.ts", status: "added" },
    ]);
    scm.getDiff.mockResolvedValue([]);
  });

  it("Review_ShowsVersionsSinceLiveAndTheFilesOfTheVersion", async () => {
    renderDialog();

    expect(await screen.findByText("Files in v13 (2)")).toBeVisible();
    expect(scm.getDiffSummary).toHaveBeenCalledWith({ from: C12, to: C13 });
    expect(screen.getByText("functions/orders/create-order.ts")).toBeVisible();
    const live = screen.getAllByText("Add stripe webhook").at(-1)?.closest("li") as HTMLElement;
    expect(within(live).getByText("Live")).toBeVisible();
    expect(service.current.deploy).not.toHaveBeenCalled();
  });

  it("Review_WarnsAboutUnsavedChangesAndValuesNotSet", async () => {
    service.current.getWorkspace.mockResolvedValue(
      workspaceFixture({ files: [{ path: "lib/pricing.ts", hash: "h", size: 1, status: "modified" }] }),
    );
    scm.getDiff.mockResolvedValue([{ path: "lib/pricing.ts", status: "added", oldContent: null, newContent: "const v = ctx.config.VAT_RATE;" }]);
    scm.getConfigStatus.mockResolvedValue({ config: { VAT_RATE: { set: false } }, secrets: {} });
    renderDialog();

    expect(await screen.findByText(/You have 1 change that is not saved/)).toBeVisible();
    expect(await screen.findByText("1 value is not set:")).toBeVisible();
    // A warning only: deploying stays possible.
    expect(screen.getByRole("button", { name: DEPLOY_V13 })).toBeEnabled();
  });

  it("Deploy_FollowsTheStepsToLive", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "stage", data: record({ status: "succeeded", stage: "done" }) }]));
    renderDialog();
    fireEvent.click(await screen.findByRole("button", { name: DEPLOY_V13 }));

    expect(await screen.findByText("v13 is live")).toBeVisible();
    expect(service.current.deploy).toHaveBeenCalledWith(C13);
    expect(screen.getByText("All 7 steps done")).toBeVisible();
  });

  it("Failed_ShowsAPlainReasonWithItsFix_AndDeploysAgain", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "stage", data: failedRecord }]));
    renderDialog();
    fireEvent.click(await screen.findByRole("button", { name: DEPLOY_V13 }));

    expect(await screen.findByText("A package needs an update")).toBeVisible();
    expect(screen.getByText("Nothing changed in live. v12 is still running.")).toBeVisible();
    expect(screen.getByText("update axios to 1.7.4")).toBeVisible();
    expect(screen.getByRole("button", { name: "Open Packages" })).toBeVisible();

    fireEvent.click(screen.getByRole("button", { name: "Deploy again" }));
    await waitFor(() => expect(service.current.deploy).toHaveBeenCalledTimes(2));
  });

  it("StartRefused_StaysOnReviewWithTheReason", async () => {
    service.current.deploy.mockRejectedValue({ status: 409, errors: { message: "A deploy is already running." } });
    renderDialog();
    fireEvent.click(await screen.findByRole("button", { name: DEPLOY_V13 }));

    expect(await screen.findByText("A deploy is already running.")).toBeVisible();
    expect(screen.getByRole("button", { name: "Deploy again" })).toBeVisible();
  });

  it("FollowsARunningDeploy_WithoutStartingAnother", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "stage", data: record({ deployId: "d9", status: "succeeded", stage: "done" }) }]));
    renderDialog({ runningDeployId: "d9" });

    expect(await screen.findByText("v13 is live")).toBeVisible();
    expect(service.current.deploy).not.toHaveBeenCalled();
    expect(service.current.openStream).toHaveBeenCalledWith("/functionapp/deploys/d9/events", expect.anything());
  });
});

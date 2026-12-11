import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor, within } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, settingsFixture, sseBody, workspaceFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";
import { FnServiceError } from "@/modules/logic/function-app/services/fn-service.client";
import { useDeployDialog, useDeployLimit } from "@/modules/logic/function-app/components/deploy-dialog/deploy-store";
import type { IDeployRecord, IWorkspaceCommit } from "@/modules/logic/function-app/types/function-app.types";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
const scm = vi.hoisted(() => ({ getDiffSummary: vi.fn(), getDiff: vi.fn() }));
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
vi.mock("@/modules/logic/function-app/components/scm/scm.service", () => ({ scmService: scm }));
const iam = vi.hoisted(() => ({ has: new Set<string>(), systemOnly: undefined as string | undefined }));
vi.mock("@blocks-idp/iam/hooks/use-grant-scope", () => ({ useSystemOnlyReason: () => iam.systemOnly }));
vi.mock("@blocks-idp/iam/services/permission.service", () => ({
  permissionService: {
    getPermissions: async ({ filter }: { filter: { resources: string[] } }) => ({
      data: filter.resources.filter((resource) => iam.has.has(resource)).map((resource) => ({ resource, description: "", isArchived: false })),
    }),
  },
}));

import { DeployDialog } from "@/modules/logic/function-app/components/deploy-dialog/deploy-dialog";

const C13 = "c13aaaaaaa";
const C12 = "c12aaaaaaa";
const PERMISSION_MISSING = "permission-missing";
const DEPLOY_V13 = "Deploy v13";
const DEPLOY_AGAIN = "Deploy again";
const LIVE_V13 = "v13 is live";
const SUCCEEDED: Partial<IDeployRecord> = { status: "succeeded", stage: "done" };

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
    service.current.getConfigStatus.mockResolvedValue({ config: { VAT_RATE: { set: false } }, secrets: {} });
    renderDialog();

    expect(await screen.findByText(/You have 1 change that is not saved/)).toBeVisible();
    expect(await screen.findByText("1 value is not set:")).toBeVisible();
    // A warning only: deploying stays possible.
    expect(screen.getByRole("button", { name: DEPLOY_V13 })).toBeEnabled();
  });

  it("Deploy_FollowsTheStepsToLive", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "stage", data: record(SUCCEEDED) }]));
    renderDialog();
    fireEvent.click(await screen.findByRole("button", { name: DEPLOY_V13 }));

    expect(await screen.findByText(LIVE_V13)).toBeVisible();
    expect(service.current.deploy).toHaveBeenCalledWith(C13);
    expect(screen.getByText("All 9 steps done")).toBeVisible();
  });

  it("Succeeded_RecordsTheLiveCommitAndTheBuildLockfileInOs_Once", async () => {
    // OS BE never asks the service: the console carries the result (live commit, lockfile text as stored).
    const lockfile = '{ "lockfileVersion": 3, "packages": {} }';
    service.current.getDeployLockfile.mockResolvedValue(lockfile);
    service.current.recordLive.mockResolvedValue(settingsFixture({ deployedCommitId: C13 }));
    service.current.openStream.mockResolvedValue(sseBody([{ event: "stage", data: record(SUCCEEDED) }]));
    renderDialog();
    fireEvent.click(await screen.findByRole("button", { name: DEPLOY_V13 }));

    await waitFor(() => expect(service.current.recordLive).toHaveBeenCalledWith({ deployId: "d1", kind: "deploy", commitId: C13, lockfile }));
    expect(service.current.getDeployLockfile).toHaveBeenCalledWith("d1");
    expect(service.current.recordLive).toHaveBeenCalledTimes(1);
  });

  it("Failed_RecordsNothingInOs", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "stage", data: failedRecord }]));
    renderDialog();
    fireEvent.click(await screen.findByRole("button", { name: DEPLOY_V13 }));

    expect(await screen.findByText("A package needs an update")).toBeVisible();
    expect(service.current.recordLive).not.toHaveBeenCalled();
  });

  it("Failed_ShowsAPlainReasonWithItsFix_AndDeploysAgain", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "stage", data: failedRecord }]));
    renderDialog();
    fireEvent.click(await screen.findByRole("button", { name: DEPLOY_V13 }));

    expect(await screen.findByText("A package needs an update")).toBeVisible();
    expect(screen.getByText("Nothing changed in live. v12 is still running.")).toBeVisible();
    expect(screen.getByText("update axios to 1.7.4")).toBeVisible();
    expect(screen.getByRole("button", { name: "Open Packages" })).toBeVisible();

    fireEvent.click(screen.getByRole("button", { name: DEPLOY_AGAIN }));
    await waitFor(() => expect(service.current.deploy).toHaveBeenCalledTimes(2));
  });

  it("Failed_ListsEveryErrorAndWarning_WithFileLinks", async () => {
    const many = record({
      status: "failed",
      stage: "done",
      report: {
        buildId: "b",
        status: "failed",
        stage: "lint",
        hash: "",
        durationsMs: {},
        errors: [
          { code: "FN_BUILD_LINT", where: "functions/a.ts:3:5", message: "first problem", fix: "fix one" },
          { code: "FN_BUILD_LINT", where: "functions/b.ts:9:1", message: "second problem", fix: "fix two" },
        ],
        warnings: [{ code: "FN_BUILD_LINT", where: "lib/w.ts:1:1", message: "a warning", fix: "fix w" }],
      },
    });
    service.current.openStream.mockResolvedValue(sseBody([{ event: "stage", data: many }]));
    renderDialog();
    fireEvent.click(await screen.findByRole("button", { name: DEPLOY_V13 }));

    expect(await screen.findByText("first problem")).toBeVisible();
    expect(screen.getByText("second problem")).toBeVisible();
    expect(screen.getByText("a warning")).toBeVisible();
    expect(screen.getByRole("button", { name: "functions/a.ts:3:5" })).toBeVisible();
    expect(screen.getByRole("button", { name: "functions/b.ts:9:1" })).toBeVisible();
  });

  it("StartRefused_StaysOnReviewWithTheReason", async () => {
    service.current.deploy.mockRejectedValue({ status: 409, errors: { message: "A deploy is already running." } });
    renderDialog();
    fireEvent.click(await screen.findByRole("button", { name: DEPLOY_V13 }));

    expect(await screen.findByText("A deploy is already running.")).toBeVisible();
    expect(screen.getByRole("button", { name: DEPLOY_AGAIN })).toBeVisible();
  });

  it("StartRefused_FunctionInUse_NamesTheWorkflowAndStep_AndStaysOnReview", async () => {
    const text = "Published workflows call functions this version removes: Send invoice (step Charge) -> checkout. Keep those functions (same ids), or change the workflows first.";
    service.current.deploy.mockRejectedValue(new FnServiceError(409, "FN_DEPLOY_FUNCTION_IN_USE", text, "Keep the functions (and their ids), or change those workflows first."));
    renderDialog();
    fireEvent.click(await screen.findByRole("button", { name: DEPLOY_V13 }));

    expect(await screen.findByRole("alert")).toHaveTextContent("Send invoice (step Charge) -> checkout");
    expect(screen.getByRole("button", { name: DEPLOY_AGAIN })).toBeVisible();
  });

  it("StartRefused_WorkflowsUnreadable_ShowsTheRetryText", async () => {
    service.current.deploy.mockRejectedValue(new FnServiceError(503, "FN_DEPLOY_WORKFLOWS_UNAVAILABLE", "The published workflows could not be checked.", "Try again in a moment."));
    renderDialog();
    fireEvent.click(await screen.findByRole("button", { name: DEPLOY_V13 }));

    expect(await screen.findByText("The published workflows could not be checked.")).toBeVisible();
  });

  it("Warnings_OfARunningOrLiveDeploy_AreListedWithoutBlockingIt", async () => {
    const warning = { code: "FN_DEPLOY_STEP_WARNING", message: "Workflow Send invoice step Charge calls checkout; it is now Private: runs without a signed-in user will get 401.", fix: "Check the step." };
    service.current.openStream.mockResolvedValue(sseBody([{ event: "stage", data: record({ ...SUCCEEDED, warnings: [warning] }) }]));
    renderDialog();
    fireEvent.click(await screen.findByRole("button", { name: DEPLOY_V13 }));

    expect(await screen.findByText(LIVE_V13)).toBeVisible();
    expect(screen.getByTestId("deploy-warnings")).toHaveTextContent("it is now Private: runs without a signed-in user will get 401.");
  });

  it("NoWarnings_ShowNoWarningBox", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "stage", data: record(SUCCEEDED) }]));
    renderDialog();
    fireEvent.click(await screen.findByRole("button", { name: DEPLOY_V13 }));

    expect(await screen.findByText(LIVE_V13)).toBeVisible();
    expect(screen.queryByTestId("deploy-warnings")).toBeNull();
  });

  it("FollowsARunningDeploy_WithoutStartingAnother", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "stage", data: record({ deployId: "d9", status: "succeeded", stage: "done" }) }]));
    renderDialog({ runningDeployId: "d9" });

    expect(await screen.findByText(LIVE_V13)).toBeVisible();
    expect(service.current.deploy).not.toHaveBeenCalled();
    expect(service.current.openStream).toHaveBeenCalledWith("/deploys/d9/events", expect.anything(), null);
  });

  it("StartRefused_AnotherDeployRuns_NamesItsVersionPlaceAndAuthor_AndOpensIt", async () => {
    const active = { deployId: "d7", kind: "deploy" as const, commitId: C12, status: "queued" as const, stage: "queued" as const, queuePosition: 3, createdAt: new Date(Date.now() - 90_000).toISOString(), requestedBy: "u1" };
    service.current.getDeploy.mockResolvedValue(record({ ...active, tenantId: "t1" }));
    service.current.deploy.mockRejectedValue(new FnServiceError(409, "FN_DEPLOY_IN_PROGRESS", "A deploy is already running for this project.", "Wait for it to finish or cancel it.", { activeDeploy: active }));
    renderDialog();
    fireEvent.click(await screen.findByRole("button", { name: DEPLOY_V13 }));

    const notice = await screen.findByTestId("deploy-busy");
    await waitFor(() => expect(notice).toHaveTextContent(/A deploy is already running for this project \(v12, waiting for a build slot, 3rd in line, started .+ by nadia\)\. Wait for it to finish or cancel it\./));
    fireEvent.click(within(notice).getByRole("button", { name: "Open the running deploy" }));
    expect(useDeployDialog.getState().request).toEqual({ deployId: "d7", commitId: C12, readOnly: true });
  });

  it("StartRefused_BuildsPerHourReached_ShowsTheServerText_AndKeepsTheLimitForTheDeployButton", async () => {
    const text = "This project has reached 20 builds in the last hour. Try again at 11:00 (UTC).";
    service.current.deploy.mockRejectedValue(new FnServiceError(429, "FN_DEPLOY_RATE_LIMIT", text, "Try again after the Retry-After seconds.", { retryAfterSeconds: 600 }));
    renderDialog();
    fireEvent.click(await screen.findByRole("button", { name: DEPLOY_V13 }));

    expect(await screen.findByText(text)).toBeVisible();
    expect(useDeployLimit.getState()).toMatchObject({ message: text, until: expect.any(Number) as number });
    expect((useDeployLimit.getState().until ?? 0) - Date.now()).toBeGreaterThan(590_000);
  });

  it("WaitingForABuildSlot_ShowsItsPlace_AndCanBeCancelled", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "stage", data: record({ deployId: "d9", status: "queued", stage: "queued", queuePosition: 2 }) }]));
    renderDialog({ runningDeployId: "d9" });

    expect(await screen.findByText("Waiting for a build slot (2nd in line)")).toBeVisible();
    fireEvent.click(screen.getByRole("button", { name: "Cancel deploy" }));
    await waitFor(() => expect(service.current.cancelDeploy).toHaveBeenCalledWith("d9"));
  });

  it("Cancelled_SaysNothingChanged_AndOffersToDeployAgain", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "stage", data: record({ deployId: "d9", status: "cancelled", stage: "done" }) }]));
    renderDialog({ runningDeployId: "d9" });

    expect(await screen.findByText("Deploy cancelled")).toBeVisible();
    expect(screen.getByText("Nothing was changed; the live version keeps running.")).toBeVisible();
    expect(screen.queryByRole("button", { name: "Cancel deploy" })).toBeNull();
    expect(screen.getByRole("button", { name: DEPLOY_AGAIN })).toBeVisible();
  });

  describe("function permissions", () => {
    const settingsFile = (id: string, content: object) => ({ path: `.blocks/functions/${id}.json`, status: "added", oldContent: null, newContent: JSON.stringify(content) });
    const ORDERS = "fn::orders::k3f9x2ab";

    beforeEach(() => {
      iam.has = new Set();
      iam.systemOnly = undefined;
      scm.getDiff.mockImplementation(async ({ to }: { to: string }) =>
        to === C13
          ? [settingsFile("orders", { visibility: "private", access: { resource: ORDERS } }), settingsFile("search", { visibility: "public" })]
          : [settingsFile("refund", { visibility: "private", access: { resource: "fn::refund::a1b2c3d4" } })],
      );
    });

    it("PrivateFunctionWithoutItsPermissionInIam_BlocksTheDeploy_WithALinkToItsTrigger", async () => {
      renderDialog();

      expect(await screen.findByTestId(PERMISSION_MISSING)).toHaveTextContent("orders: permission not in IAM. Open Trigger › Retry.");
      expect(screen.getByRole("button", { name: "Open Trigger" })).toBeVisible();
      expect(screen.getByRole("button", { name: DEPLOY_V13 })).toBeDisabled();
    });

    it("MissingPermission_WithoutIamRights_SaysSoPlainly", async () => {
      iam.systemOnly = "System only";
      renderDialog();

      expect(await screen.findByTestId("permission-no-rights")).toHaveTextContent("You can’t create IAM permissions.");
    });

    it("MissingPermission_WithIamRights_HasNoNoRightsText", async () => {
      renderDialog();

      await screen.findByTestId(PERMISSION_MISSING);
      expect(screen.queryByTestId("permission-no-rights")).toBeNull();
    });

    it("PermissionInIam_Deploys_AndRemovedFunctionsSayTheirPermissionStays", async () => {
      iam.has = new Set([ORDERS]);
      renderDialog();

      expect(await screen.findByTestId("permission-removed")).toHaveTextContent("refund removed. Its permission stays in IAM");
      await waitFor(() => expect(screen.getByRole("button", { name: DEPLOY_V13 })).toBeEnabled());
      expect(screen.queryByTestId(PERMISSION_MISSING)).toBeNull();
    });

    it("FnServiceRefusal_FnPermissionMissing_IsShownPlainly", async () => {
      iam.has = new Set([ORDERS]);
      service.current.deploy.mockRejectedValue({ status: 409, errors: { code: "FN_PERMISSION_MISSING", message: "orders" } });
      renderDialog();

      await waitFor(() => expect(screen.getByRole("button", { name: DEPLOY_V13 })).toBeEnabled());
      fireEvent.click(screen.getByRole("button", { name: DEPLOY_V13 }));
      expect(await screen.findByRole("alert")).toHaveTextContent("A function's permission is not in IAM. Open its Trigger › Retry, then deploy again. orders");
    });
  });
});

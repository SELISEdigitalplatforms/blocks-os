import { beforeEach, describe, expect, it, vi } from "vitest";
import { screen, within } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, sseBody } from "@/modules/logic/function-app/test-utils/function-app-fixtures";
import type { IDeployRecord } from "@/modules/logic/function-app/types/function-app.types";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
    return service.current;
  },
}));

import { DeployDialog } from "@/modules/logic/function-app/components/deploy-dialog/deploy-dialog";

const record = (patch: Partial<IDeployRecord>): IDeployRecord => ({
  deployId: "d1",
  tenantId: "t1",
  kind: "deploy",
  commitId: "e93b047aaa",
  status: "running",
  stage: "building",
  createdAt: new Date().toISOString(),
  updatedAt: new Date().toISOString(),
  warnings: [],
  ...patch,
});

const renderDialog = () =>
  renderWithProviders(
    <MemoryRouter>
      <DeployDialog commitId="e93b047aaa" previousLive="a41f9c2bbb" onClose={vi.fn()} />
    </MemoryRouter>,
  );

const stepRow = (name: string) => screen.getByText(name).closest("li") as HTMLElement;

describe("DeployDialog", () => {
  beforeEach(() => {
    service.current = createServiceMock();
    service.current.deploy.mockResolvedValue({ deployId: "d1" });
    service.current.getCommit.mockResolvedValue({ id: "e93b047aaa", message: "Validate order input" });
  });

  it("follows the deploy events to live", async () => {
    service.current.openStream.mockResolvedValue(
      sseBody([
        { event: "stage", data: record({ stage: "building" }) },
        { event: "stage", data: record({ stage: "rolling-out", report: { buildId: "b", status: "succeeded", stage: "image", hash: "h", durationsMs: { typecheck: 6000 }, errors: [], warnings: [] } }) },
        { event: "stage", data: record({ status: "succeeded", stage: "done" }) },
      ]),
    );
    renderDialog();

    expect(await screen.findByText(/Live on/)).toBeVisible();
    expect(service.current.deploy).toHaveBeenCalledWith("e93b047aaa");
    expect(service.current.openStream).toHaveBeenCalledWith("/functionapp/deploys/d1/events", expect.anything());
    expect(screen.getByRole("button", { name: "Open dashboard" })).toBeVisible();
  });

  it("a failed build shows the step that failed, the problem and its fix", async () => {
    service.current.openStream.mockResolvedValue(
      sseBody([
        {
          event: "stage",
          data: record({
            status: "failed",
            stage: "done",
            report: {
              buildId: "b",
              status: "failed",
              stage: "sca",
              hash: "",
              durationsMs: {},
              errors: [{ code: "FN_SCA_VULN_HIGH", where: "axios@1.6.0", message: "Known security hole in axios 1.6.0.", fix: "update axios to 1.7.4" }],
              warnings: [],
            },
          }),
        },
      ]),
    );
    renderDialog();

    expect(await screen.findByText("Build failed")).toBeVisible();
    expect(screen.getByText(/FN_SCA_VULN_HIGH · axios@1.6.0/)).toBeVisible();
    expect(screen.getByText("Fix: update axios to 1.7.4")).toBeVisible();
    expect(within(stepRow("Package check")).getByText("1 problem")).toBeVisible();
    expect(within(stepRow("Build image")).getByText("skipped")).toBeVisible();
    expect(screen.getByRole("button", { name: "Open Packages" })).toBeVisible();
    // The live commit is named: nothing changed in live.
    expect(screen.getByText("a41f9c2")).toBeVisible();
  });

  it("reads the record when the event stream cannot be opened", async () => {
    service.current.openStream.mockRejectedValue(new Error("stream 502"));
    service.current.getDeploy.mockResolvedValue(record({ status: "succeeded", stage: "done" }));
    renderDialog();

    expect(await screen.findByText(/Live on/)).toBeVisible();
    expect(service.current.getDeploy).toHaveBeenCalledWith("d1");
  });

  it("follows a deploy that is already running without starting another", async () => {
    service.current.openStream.mockResolvedValue(sseBody([{ event: "stage", data: record({ deployId: "d9", status: "succeeded", stage: "done" }) }]));
    renderWithProviders(
      <MemoryRouter>
        <DeployDialog commitId="e93b047aaa" previousLive={null} runningDeployId="d9" onClose={vi.fn()} />
      </MemoryRouter>,
    );

    expect(await screen.findByText(/Live on/)).toBeVisible();
    expect(service.current.deploy).not.toHaveBeenCalled();
    expect(service.current.openStream).toHaveBeenCalledWith("/functionapp/deploys/d9/events", expect.anything());
  });

  it("says so when the deploy cannot start", async () => {
    service.current.deploy.mockRejectedValue({ status: 409, errors: { code: "FN_NOT_PODS", message: "This project does not run on the function app." } });
    renderDialog();
    expect(await screen.findByText("Deploy not started")).toBeVisible();
    expect(screen.getByText("This project does not run on the function app.")).toBeVisible();
  });
});

import { beforeEach, describe, expect, it, vi } from "vitest";
import { screen } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, settingsFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";
import type { IBuildEntry, IDeployEntry } from "@/modules/logic/function-app/types/function-app.types";
import { canRollBackTo, deployLabel, failedStepOf, sbomComponents } from "@/modules/logic/function-app/utils/deploy-history";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
    return service.current;
  },
}));
vi.mock("@/components/breadcrumb/breadcrumb", () => ({ default: () => null }));

import { DeployDetailPage } from "@/modules/logic/function-app/pages/deploy-detail-page/deploy-detail-page";
import { LastDeployBanner } from "@/modules/logic/function-app/components/last-deploy-banner/last-deploy-banner";

const entry = (patch: Partial<IDeployEntry> = {}): IDeployEntry => ({
  deployId: "d1",
  tenantId: "t1",
  kind: "deploy",
  commitId: "e93b047aaa",
  buildId: "b1",
  requestedBy: "u1",
  requestedAt: "2026-12-02T09:14:00Z",
  status: "failed",
  stage: "done",
  errorCode: "FN_DEPLOY_BUILD_FAILED",
  finishedAt: "2026-12-02T09:14:38Z",
  ...patch,
});

const report = JSON.stringify({
  buildId: "b1",
  status: "failed",
  stage: "sca",
  hash: "",
  durationsMs: { typecheck: 6000 },
  errors: [{ code: "FN_SCA_VULN_HIGH", where: "axios@1.6.0", message: "Known security hole in axios 1.6.0.", fix: "update axios to 1.7.4" }],
  warnings: [],
});

const build = (patch: Partial<IBuildEntry> = {}): IBuildEntry => ({
  id: "b1",
  deployId: "d1",
  commitId: "e93b047aaa",
  status: "failed",
  stage: "sca",
  durationsMs: {},
  errorCount: 1,
  warningCount: 0,
  codes: ["FN_SCA_VULN_HIGH"],
  reportJson: report,
  log: "#1 started\n#5 package check failed",
  sbomJson: JSON.stringify({ components: [{ name: "zod", version: "3.23.8" }, { name: "axios", version: "1.6.0" }] }),
  startedAt: null,
  finishedAt: null,
  receivedAt: "2026-12-02T09:14:38Z",
  ...patch,
});

describe("DeployDetailPage", () => {
  beforeEach(() => {
    service.current = createServiceMock();
    service.current.getSettings.mockResolvedValue(settingsFixture({ deployedCommitId: "a41f9c2bbb" }));
    service.current.getDeploys.mockResolvedValue({ items: [entry()], totalCount: 1 });
    service.current.getDeploy.mockRejectedValue({ status: 404, errors: {} });
    service.current.getBuild.mockResolvedValue(build());
    service.current.getCommit.mockResolvedValue({ id: "e93b047aaa", message: "Validate order input" });
  });

  it("shows a failed deploy from the stored build: problem with fix, build log, and the image's packages", async () => {
    renderWithProviders(
      <MemoryRouter initialEntries={["/app/p1/functions/-/deploys/d1"]}>
        <Routes>
          <Route path="/app/p1/functions/-/deploys/:deployId" element={<DeployDetailPage />} />
        </Routes>
      </MemoryRouter>,
    );

    expect(await screen.findByText("Deploy failed")).toBeVisible();
    expect(screen.getByText("Nothing changed in live. It still runs a41f9c2.")).toBeVisible();
    expect(await screen.findByText(/#5 package check failed/)).toBeVisible();
    expect(screen.getAllByText(/FN_SCA_VULN_HIGH/).length).toBeGreaterThan(0);
    expect(screen.getByText("Fix: update axios to 1.7.4", { selector: "p" })).toBeVisible();
    expect(screen.getByRole("button", { name: "Download log" })).toBeEnabled();
    expect(screen.getByRole("button", { name: "Deploy again" })).toBeVisible();
  });
});

describe("LastDeployBanner", () => {
  beforeEach(() => {
    service.current = createServiceMock();
    service.current.getSettings.mockResolvedValue(settingsFixture({ deployedCommitId: "a41f9c2bbb" }));
    service.current.getBuilds.mockResolvedValue({ items: [build()], totalCount: 1 });
  });

  it("names the failed step and links to the details while the newest deploy failed", async () => {
    service.current.getDeploys.mockResolvedValue({ items: [entry()], totalCount: 1 });
    renderWithProviders(
      <MemoryRouter>
        <LastDeployBanner />
      </MemoryRouter>,
    );
    expect(await screen.findByText(/Last deploy failed · Package check/)).toBeVisible();
    expect(screen.getByRole("link", { name: "View details" })).toBeVisible();
  });

  it("stays away once a later deploy succeeded", async () => {
    service.current.getDeploys.mockResolvedValue({ items: [entry({ deployId: "d2", status: "succeeded" }), entry()], totalCount: 2 });
    renderWithProviders(
      <MemoryRouter>
        <LastDeployBanner />
      </MemoryRouter>,
    );
    await screen.findByText((_, element) => element === document.body);
    expect(screen.queryByText(/Last deploy failed/)).not.toBeInTheDocument();
  });
});

describe("deploy history", () => {
  const settings = settingsFixture({ deployedCommitId: "c2", previousCommitId: "c1" });

  it("labels deploys: live, replaced (rollback only to the previous), failed, cancelled", () => {
    expect(deployLabel(entry({ status: "succeeded", commitId: "c2" }), settings)).toBe("live");
    expect(deployLabel(entry({ status: "superseded" }), settings)).toBe("cancelled");
    expect(canRollBackTo(entry({ status: "succeeded", commitId: "c1" }), settings)).toBe(true);
    expect(canRollBackTo(entry({ status: "succeeded", commitId: "c0" }), settings)).toBe(false);
  });

  it("reads the failed step from the stored report and the SBOM packages", () => {
    expect(failedStepOf(build())).toBe("packageCheck");
    expect(sbomComponents(build().sbomJson).map((item) => item.name)).toEqual(["axios", "zod"]);
    expect(sbomComponents("not json")).toEqual([]);
  });
});

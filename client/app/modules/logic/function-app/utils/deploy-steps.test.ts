import { describe, expect, it } from "vitest";
import type { IDeployRecord } from "@/modules/logic/function-app/types/function-app.types";
import { deployOutcome, deployProblems, deploySteps } from "@/modules/logic/function-app/utils/deploy-steps";

const record = (patch: Partial<IDeployRecord>): IDeployRecord => ({
  deployId: "d1",
  tenantId: "t1",
  kind: "deploy",
  status: "running",
  stage: "building",
  createdAt: "2026-12-02T09:00:00Z",
  updatedAt: "2026-12-02T09:00:10Z",
  warnings: [],
  ...patch,
});

const states = (r: IDeployRecord) => deploySteps(r).map((step) => step.state);

describe("deploy steps", () => {
  it("a failed package check marks the steps after it skipped and counts its problem", () => {
    const failed = record({
      status: "failed",
      stage: "done",
      report: {
        buildId: "b1",
        status: "failed",
        stage: "sca",
        hash: "",
        durationsMs: { validate: 1000, sast: 3000, typecheck: 6000, packages: 9000 },
        errors: [{ code: "FN_SCA_VULN_HIGH", where: "axios@1.6.0", message: "CVE", fix: "update axios to 1.7.4" }],
        warnings: [],
      },
    });
    expect(states(failed)).toEqual(["done", "done", "done", "failed", "skipped", "skipped", "skipped"]);
    expect(deploySteps(failed)[3].problems).toBe(1);
    expect(deploySteps(failed)[0].durationMs).toBe(4000);
    expect(deployOutcome(failed)).toBe("failed");
  });

  it("a rollout shows the build done and traffic switching", () => {
    expect(states(record({ stage: "rolling-out" })).slice(-2)).toEqual(["done", "running"]);
  });

  it("a rollout failure after a good build points at Switch traffic and shows the service problem", () => {
    const failed = record({ status: "failed", stage: "done", error: { code: "FN_DEPLOY_ROLLOUT_FAILED", message: "pods not ready", fix: "check logs" } });
    expect(states(failed).at(-1)).toBe("failed");
    expect(deployProblems(failed)[0].code).toBe("FN_DEPLOY_ROLLOUT_FAILED");
  });

  it("a superseded deploy is over (not running forever)", () => {
    expect(deployOutcome(record({ status: "superseded" }))).toBe("failed");
  });
});

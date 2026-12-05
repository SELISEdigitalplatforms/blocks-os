import { describe, expect, it } from "vitest";
import type { IDeployRecord } from "@/modules/logic/function-app/types/function-app.types";
import { DEPLOY_STEPS, deployOutcome, deployProblems, deploySteps, stepOfCode } from "@/modules/logic/function-app/utils/deploy-steps";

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

/** `BUILD_STAGES` of blocks-functions `packages/contracts/src/build.ts`. */
const BACKEND_STAGES = ["validate", "hash", "sast", "packages", "typecheck", "lint", "bundle", "sca", "start", "image"];

describe("deploy steps", () => {
  it("TheStepsCoverTheBackendStagesInTheBackendOrder", () => {
    expect(DEPLOY_STEPS.flatMap((step) => step.stages)).toEqual(BACKEND_STAGES);
  });

  it("ALintFailure_FailsTheLintStep_AndSkipsTheRest", () => {
    const failed = record({
      status: "failed",
      stage: "done",
      report: { buildId: "b", status: "failed", stage: "lint", hash: "", durationsMs: { lint: 500 }, errors: [{ code: "FN_BUILD_LINT", where: "functions/a.ts:3:1", message: "m", fix: "f" }], warnings: [] },
    });
    const steps = deploySteps(failed);
    expect(steps.map((step) => step.state)).toEqual(["done", "done", "done", "failed", "skipped", "skipped", "skipped", "skipped", "skipped"]);
    expect(steps[3]).toMatchObject({ key: "lintCheck", problems: 1, durationMs: 500 });
  });

  it("EachBuildCode_MapsToTheStepOfItsStage", () => {
    expect(stepOfCode("FN_BUILD_LINT")).toBe("lintCheck");
    expect(stepOfCode("FN_BUILD_BUNDLE")).toBe("bundle");
    expect(stepOfCode("FN_PKG_NOT_FOUND")).toBe("install");
    expect(stepOfCode("FN_SCA_SECRET")).toBe("packageCheck");
    expect(stepOfCode("FN_IMAGE_PUSH")).toBe("buildImage");
    expect(stepOfCode("FN_DEPLOY_ROLLOUT_FAILED")).toBeNull();
  });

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
    expect(states(failed)).toEqual(["done", "done", "done", "done", "done", "failed", "skipped", "skipped", "skipped"]);
    expect(deploySteps(failed)[5].problems).toBe(1);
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

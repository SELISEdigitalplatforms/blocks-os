import { describe, expect, it } from "vitest";
import { deployFailure, deployWarnings, locationOfFinding, problemGroups } from "@/modules/logic/function-app/utils/deploy-failure";
import type { IDeployRecord } from "@/modules/logic/function-app/types/function-app.types";

const failed = (code: string, where: string): IDeployRecord => ({
  deployId: "d1",
  tenantId: "t1",
  kind: "deploy",
  status: "failed",
  stage: "done",
  createdAt: "",
  updatedAt: "",
  warnings: [],
  report: { buildId: "b", status: "failed", stage: "typecheck", hash: "", durationsMs: {}, errors: [{ code, where, message: "m", fix: "f" }], warnings: [] },
});

describe("deployFailure", () => {
  it("PackageProblem_OffersPackages", () => {
    expect(deployFailure(failed("FN_SCA_VULN_HIGH", "axios@1.6.0"))).toMatchObject({ titleKey: "SCM.FAIL_PACKAGE", action: "packages" });
  });

  it("TypeError_InAFile_OffersThatFile", () => {
    expect(deployFailure(failed("FN_BUILD_TYPE", "lib/pricing.ts:12:3"))).toMatchObject({ titleKey: "SCM.FAIL_TYPE", action: "file" });
  });

  it("NoReport_FallsBackToAPlainTitle", () => {
    expect(deployFailure(null)).toEqual({ titleKey: "SCM.FAIL_UNKNOWN", finding: null, action: null });
  });
});

const withErrors = (errors: { code: string; where: string }[]): IDeployRecord => ({
  ...failed("FN_BUILD_TYPE", ""),
  report: {
    buildId: "b",
    status: "failed",
    stage: "lint",
    hash: "",
    durationsMs: {},
    errors: errors.map((item) => ({ ...item, message: `m ${item.where}`, fix: "f" })),
    warnings: [{ code: "FN_BUILD_LINT", where: "lib/w.ts:1:1", message: "warn", fix: "f" }],
  },
  warnings: [{ code: "FN_DEPLOY_PRUNE_FAILED", message: "prune", fix: "later" }],
});

describe("deploy problems", () => {
  it("LintError_HasItsOwnTitle", () => {
    expect(deployFailure(failed("FN_BUILD_LINT", "functions/a.ts:2:1"))).toMatchObject({ titleKey: "SCM.FAIL_LINT", action: "file" });
  });

  it("ActionInUse_AndActionsFailed_HaveTitles_InUseOpensTheActionsFile", () => {
    expect(deployFailure(failed("FN_DEPLOY_ACTION_IN_USE", ""))).toMatchObject({ titleKey: "SCM.FAIL_ACTION_IN_USE", action: "actions" });
    expect(deployFailure(failed("FN_DEPLOY_ACTIONS_FAILED", ""))).toMatchObject({ titleKey: "SCM.FAIL_ACTIONS_FAILED", action: null });
  });

  it("LocationOfFinding_ReadsFileLineAndColumn", () => {
    const at = (where: string) => locationOfFinding({ code: "c", where, message: "", fix: "" });
    expect(at("lib/pricing.ts:12:3")).toEqual({ path: "lib/pricing.ts", line: 12, column: 3 });
    expect(at("functions/a.ts:7")).toEqual({ path: "functions/a.ts", line: 7, column: null });
    expect(at(".blocks/actions.json")).toEqual({ path: ".blocks/actions.json", line: null, column: null });
    expect(at("axios@1.6.0")).toBeNull();
    expect(at("")).toBeNull();
  });

  it("ProblemGroups_KeepEveryError_GroupedByStepInDeployOrder", () => {
    const groups = problemGroups(
      withErrors([
        { code: "FN_BUILD_LINT", where: "functions/a.ts:1:1" },
        { code: "FN_SAST_EVAL", where: "functions/b.ts:2:1" },
        { code: "FN_BUILD_LINT", where: "functions/c.ts:3:1" },
        { code: "FN_BUILD_INTERNAL", where: "" },
      ]),
    );
    expect(groups.map((group) => [group.step, group.findings.length])).toEqual([
      ["codeCheck", 1],
      ["lintCheck", 2],
      [null, 1],
    ]);
  });

  it("DeployWarnings_JoinTheBuildAndTheServiceWarnings", () => {
    expect(deployWarnings(withErrors([])).map((item) => item.code)).toEqual(["FN_BUILD_LINT", "FN_DEPLOY_PRUNE_FAILED"]);
    expect(deployWarnings(null)).toEqual([]);
  });
});

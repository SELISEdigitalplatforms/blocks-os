import { describe, expect, it } from "vitest";
import { deployFailure } from "@/modules/logic/function-app/utils/deploy-failure";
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

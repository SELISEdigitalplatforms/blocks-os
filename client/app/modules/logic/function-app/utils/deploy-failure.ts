import { deployProblems, isPackageProblem } from "@/modules/logic/function-app/utils/deploy-steps";
import type { IBuildFinding, IDeployRecord } from "@/modules/logic/function-app/types/function-app.types";

/** What the failed deploy dialog offers to fix the problem. */
export type FailureAction = "packages" | "file" | null;

export interface IDeployFailure {
  /** i18n key (SCM section) of a short, plain title. */
  titleKey: string;
  finding: IBuildFinding | null;
  action: FailureAction;
}

const TITLES: readonly { matches: (code: string) => boolean; key: string }[] = [
  { matches: isPackageProblem, key: "SCM.FAIL_PACKAGE" },
  { matches: (code) => code === "FN_BUILD_TYPE", key: "SCM.FAIL_TYPE" },
  { matches: (code) => code.startsWith("FN_SAST_"), key: "SCM.FAIL_CODE_CHECK" },
  { matches: (code) => code.startsWith("FN_BUILD_START"), key: "SCM.FAIL_START" },
  { matches: (code) => code.startsWith("FN_BUILD_") || code === "FN_IMAGE_PUSH", key: "SCM.FAIL_BUILD" },
];

/** Where a finding points to a workspace file ("lib/pricing.ts:12:3" → "lib/pricing.ts"). */
export const fileOfFinding = (finding: IBuildFinding | null) => {
  const where = finding?.where?.trim();
  if (!where) return null;
  const path = where.split(":")[0];
  return path.endsWith(".ts") || path.endsWith(".json") ? path : null;
};

/** The first problem of a failed deploy in plain words, with the button that fixes it. */
export const deployFailure = (record: IDeployRecord | null | undefined): IDeployFailure => {
  const finding = deployProblems(record)[0] ?? null;
  if (!finding) return { titleKey: "SCM.FAIL_UNKNOWN", finding: null, action: null };
  const titleKey = TITLES.find((item) => item.matches(finding.code))?.key ?? "SCM.FAIL_UNKNOWN";
  let action: FailureAction = null;
  if (isPackageProblem(finding.code)) action = "packages";
  else if (fileOfFinding(finding)) action = "file";
  return { titleKey, finding, action };
};

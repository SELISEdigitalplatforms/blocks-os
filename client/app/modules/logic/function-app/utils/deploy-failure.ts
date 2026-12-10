import { DEPLOY_STEPS, deployProblems, isPackageProblem, stepOfCode, type DeployStepKey } from "@/modules/logic/function-app/utils/deploy-steps";
import type { IBuildFinding, IDeployRecord } from "@/modules/logic/function-app/types/function-app.types";

/** What the failed deploy dialog offers to fix the problem. */
export type FailureAction = "packages" | "file" | "actions" | null;

export interface IDeployFailure {
  /** i18n key (SCM section) of a short, plain title. */
  titleKey: string;
  finding: IBuildFinding | null;
  action: FailureAction;
}

const TITLES: readonly { matches: (code: string) => boolean; key: string }[] = [
  { matches: isPackageProblem, key: "SCM.FAIL_PACKAGE" },
  { matches: (code) => code === "FN_BUILD_TYPE", key: "SCM.FAIL_TYPE" },
  { matches: (code) => code === "FN_BUILD_LINT", key: "SCM.FAIL_LINT" },
  { matches: (code) => code === "FN_BUILD_INTERNAL", key: "SCM.FAIL_INTERNAL" },
  { matches: (code) => code === "FN_SCA_SECRET", key: "SCM.FAIL_SECRET" },
  { matches: (code) => code === "FN_DEPLOY_ACTION_IN_USE", key: "SCM.FAIL_ACTION_IN_USE" },
  { matches: (code) => code === "FN_DEPLOY_ACTIONS_FAILED", key: "SCM.FAIL_ACTIONS_FAILED" },
  { matches: (code) => code === "FN_PERMISSION_MISSING", key: "SCM.FAIL_PERMISSION_MISSING" },
  { matches: (code) => code.startsWith("FN_SAST_"), key: "SCM.FAIL_CODE_CHECK" },
  { matches: (code) => code.startsWith("FN_BUILD_START"), key: "SCM.FAIL_START" },
  { matches: (code) => code.startsWith("FN_BUILD_") || code === "FN_IMAGE_PUSH", key: "SCM.FAIL_BUILD" },
];

const FILE_AT = /^(.+?\.(?:ts|json)):(\d+)(?::(\d+))?$/;

/** Where a finding points to a workspace file, with its line when it has one ("lib/pricing.ts:12:3"). */
export const locationOfFinding = (finding: IBuildFinding | null): { path: string; line: number | null; column: number | null } | null => {
  const where = finding?.where?.trim();
  if (!where) return null;
  const match = FILE_AT.exec(where);
  if (match) return { path: match[1], line: Number(match[2]), column: match[3] ? Number(match[3]) : null };
  return where.endsWith(".ts") || where.endsWith(".json") ? { path: where, line: null, column: null } : null;
};

/** Where a finding points to a workspace file ("lib/pricing.ts:12:3" → "lib/pricing.ts"). */
export const fileOfFinding = (finding: IBuildFinding | null) => locationOfFinding(finding)?.path ?? null;

/** The deploy's problems of one step (`step` null: not tied to a step), in the order of the steps. */
export interface IProblemGroup {
  step: DeployStepKey | null;
  findings: IBuildFinding[];
}

/** All problems of a failed deploy grouped by the step they belong to (steps in deploy order, the rest last). */
export const problemGroups = (record: IDeployRecord | null | undefined): IProblemGroup[] => {
  const groups = new Map<DeployStepKey | null, IBuildFinding[]>();
  deployProblems(record).forEach((finding) => {
    const step = stepOfCode(finding.code);
    groups.set(step, [...(groups.get(step) ?? []), finding]);
  });
  const order: (DeployStepKey | null)[] = [...DEPLOY_STEPS.map((step) => step.key), null];
  return order.flatMap((step) => (groups.has(step) ? [{ step, findings: groups.get(step) ?? [] }] : []));
};

/** The warnings of the build, then the ones the service added. */
export const deployWarnings = (record: IDeployRecord | null | undefined): IBuildFinding[] => [
  ...(record?.report?.warnings ?? []),
  ...(record?.warnings ?? []).map((item) => ({ code: item.code, where: "", message: item.message, fix: item.fix })),
];

/** The first problem of a failed deploy in plain words, with the button that fixes it (the others: `problemGroups`). */
export const deployFailure = (record: IDeployRecord | null | undefined): IDeployFailure => {
  const finding = deployProblems(record)[0] ?? null;
  if (!finding) return { titleKey: "SCM.FAIL_UNKNOWN", finding: null, action: null };
  const titleKey = TITLES.find((item) => item.matches(finding.code))?.key ?? "SCM.FAIL_UNKNOWN";
  let action: FailureAction = null;
  if (isPackageProblem(finding.code)) action = "packages";
  else if (finding.code === "FN_DEPLOY_ACTION_IN_USE") action = "actions";
  else if (fileOfFinding(finding)) action = "file";
  return { titleKey, finding, action };
};

export interface IShownFinding extends IBuildFinding {
  /** Unique within one list (the same finding twice gets a counter), for React keys. */
  key: string;
}

/** The first `max` findings of a list with unique keys, and how many were left out. */
export const shownFindings = (findings: readonly IBuildFinding[], max: number): { shown: IShownFinding[]; hidden: number } => {
  const seen = new Map<string, number>();
  const shown = findings.slice(0, Math.max(0, max)).map((finding) => {
    const base = `${finding.code}|${finding.where}|${finding.message}`;
    const count = seen.get(base) ?? 0;
    seen.set(base, count + 1);
    return { ...finding, key: `${base}|${count}` };
  });
  return { shown, hidden: findings.length - shown.length };
};

/** Problem groups limited to `max` findings in all (earlier groups first); each group says how many it hides. */
export const cappedGroups = (groups: readonly IProblemGroup[], max: number) => {
  let left = max;
  return groups.map((group) => {
    const { shown, hidden } = shownFindings(group.findings, left);
    left -= shown.length;
    return { step: group.step, shown, hidden };
  });
};

import type { BuildStage, IBuildFinding, IDeployRecord } from "@/modules/logic/function-app/types/function-app.types";

export type StepState = "done" | "running" | "waiting" | "failed" | "skipped";

export interface IDeployStep {
  key: DeployStepKey;
  state: StepState;
  durationMs: number | null;
  problems: number;
}

/**
 * The steps the deploy dialog shows, in order, and the build stages each one covers. The order of the stages is the
 * order of `BUILD_STAGES` in blocks-functions (`packages/contracts/src/build.ts`): validate, hash, sast, packages,
 * typecheck, lint, bundle, sca, start, image.
 */
export const DEPLOY_STEPS = [
  { key: "codeCheck", stages: ["validate", "hash", "sast"] },
  { key: "install", stages: ["packages"] },
  { key: "typeCheck", stages: ["typecheck"] },
  { key: "lintCheck", stages: ["lint"] },
  { key: "bundle", stages: ["bundle"] },
  { key: "packageCheck", stages: ["sca"] },
  { key: "startCheck", stages: ["start"] },
  { key: "buildImage", stages: ["image"] },
  { key: "switchTraffic", stages: [] },
] as const satisfies readonly { key: string; stages: readonly BuildStage[] }[];

export type DeployStepKey = (typeof DEPLOY_STEPS)[number]["key"];

/** Which step a finding belongs to, from its code. */
export const stepOfCode = (code: string): DeployStepKey | null => {
  if (code.startsWith("FN_SAST_") || code === "FN_BUILD_LAYOUT" || code === "FN_BUILD_MANIFEST") return "codeCheck";
  if (code === "FN_BUILD_TYPE") return "typeCheck";
  if (code === "FN_BUILD_LINT") return "lintCheck";
  if (code.startsWith("FN_PKG_")) return "install";
  if (code.startsWith("FN_SCA_")) return "packageCheck";
  if (code === "FN_BUILD_BUNDLE") return "bundle";
  if (code === "FN_IMAGE_PUSH") return "buildImage";
  if (code.startsWith("FN_BUILD_START")) return "startCheck";
  return null;
};

export const stepOfStage = (stage: BuildStage): DeployStepKey =>
  DEPLOY_STEPS.find((step) => (step.stages as readonly BuildStage[]).includes(stage))?.key ?? "codeCheck";

const sumDurations = (record: IDeployRecord, stages: readonly BuildStage[]) => {
  const durations = record.report?.durationsMs ?? {};
  const values = stages.map((stage) => durations[stage]).filter((value): value is number => typeof value === "number");
  return values.length ? values.reduce((sum, value) => sum + value, 0) : null;
};

/** The step that stopped a failed deploy: the failed build stage, else the rollout. */
const failedStep = (record: IDeployRecord): DeployStepKey | null => {
  if (record.status !== "failed") return null;
  if (record.report?.status === "failed") return stepOfStage(record.report.stage);
  return "switchTraffic";
};

/**
 * The deploy dialog's steps from the service's deploy record. While building, the service only says "building", so
 * every build step shows running until the report arrives with its stage durations.
 */
export const deploySteps = (record: IDeployRecord | null | undefined): IDeployStep[] => {
  const errors = record?.report?.errors ?? [];
  const failed = record ? failedStep(record) : null;
  const failedIndex = failed ? DEPLOY_STEPS.findIndex((step) => step.key === failed) : -1;

  return DEPLOY_STEPS.map((step, index) => ({
    key: step.key,
    state: record ? stepState(record, step.key, index, failedIndex) : "waiting",
    durationMs: record ? sumDurations(record, step.stages) : null,
    problems: errors.filter((finding) => stepOfCode(finding.code) === step.key).length,
  }));
};

const ROLLOUT_STAGES = new Set(["rolling-out", "pruning"]);

const stepState = (record: IDeployRecord, key: DeployStepKey, index: number, failedIndex: number): StepState => {
  if (failedIndex >= 0) return stepStateAroundFailure(index, failedIndex);
  if (record.status === "succeeded") return "done";
  // Cancelled while it waited or built: what had not finished never ran.
  if (record.status === "cancelled") return record.report ? cancelledAfterBuild(key) : "skipped";
  const rollingOut = ROLLOUT_STAGES.has(record.stage);
  if (key === "switchTraffic") return rollingOut ? "running" : "waiting";
  if (record.report || rollingOut || record.stage === "done") return "done";
  // The service only says "building" until the report arrives: the first step runs, the rest wait.
  if (record.stage === "building") return index === 0 ? "running" : "waiting";
  return "waiting";
};

const cancelledAfterBuild = (key: DeployStepKey): StepState => (key === "switchTraffic" ? "skipped" : "done");

const stepStateAroundFailure = (index: number, failedIndex: number): StepState => {
  if (index < failedIndex) return "done";
  return index === failedIndex ? "failed" : "skipped";
};

export type DeployOutcome = "running" | "succeeded" | "failed" | "cancelled";

export const deployOutcome = (record: IDeployRecord | null | undefined): DeployOutcome => {
  if (record?.status === "succeeded") return "succeeded";
  if (record?.status === "cancelled") return "cancelled";
  if (record?.status === "failed" || record?.status === "superseded") return "failed";
  return "running";
};

/** Build errors first; a rollout or service problem when the build itself passed. */
export const deployProblems = (record: IDeployRecord | null | undefined): IBuildFinding[] => {
  const errors = record?.report?.errors ?? [];
  if (errors.length) return errors;
  return record?.error ? [{ code: record.error.code, where: "", message: record.error.message, fix: record.error.fix }] : [];
};

/** A problem the Packages page fixes (a blocked or vulnerable package). */
export const isPackageProblem = (code: string) => code.startsWith("FN_PKG_") || code.startsWith("FN_SCA_VULN") || code === "FN_SCA_LICENSE";

export type DeployGroupKey = "checks" | "bundle" | "startCheck" | "buildImage" | "switchTraffic";

/** The five groups the small steps panel shows, and the steps each one holds. */
export const DEPLOY_GROUPS: readonly { key: DeployGroupKey; steps: readonly DeployStepKey[] }[] = [
  { key: "checks", steps: ["codeCheck", "install", "typeCheck", "lintCheck"] },
  { key: "bundle", steps: ["bundle", "packageCheck"] },
  { key: "startCheck", steps: ["startCheck"] },
  { key: "buildImage", steps: ["buildImage"] },
  { key: "switchTraffic", steps: ["switchTraffic"] },
];

export interface IDeployGroup {
  key: DeployGroupKey;
  state: StepState;
  durationMs: number | null;
  problems: number;
}

const groupState = (states: readonly StepState[]): StepState => {
  for (const state of ["failed", "running"] as const) if (states.includes(state)) return state;
  for (const state of ["done", "skipped"] as const) if (states.every((item) => item === state)) return state;
  return states.includes("done") ? "running" : "waiting";
};

/** The steps folded into the five groups: a group fails or runs when one of its steps does, and sums its times. */
export const groupSteps = (steps: readonly IDeployStep[]): IDeployGroup[] =>
  DEPLOY_GROUPS.map((group) => {
    const own = steps.filter((step) => (group.steps as readonly string[]).includes(step.key));
    const times = own.map((step) => step.durationMs).filter((value): value is number => value !== null);
    return {
      key: group.key,
      state: groupState(own.map((step) => step.state)),
      durationMs: times.length ? times.reduce((sum, value) => sum + value, 0) : null,
      problems: own.reduce((sum, step) => sum + step.problems, 0),
    };
  });

import { useEffect, useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { progressOf } from "@/modules/logic/function-app/components/deploy-dialog/deploy-progress";
import { STEP_KEYS } from "@/modules/logic/function-app/components/deploy-dialog/deploy-steps-list";
import { versionNumbers } from "@/modules/logic/function-app/components/scm/scm-logic";
import { useVersions, VERSIONS_PAGE } from "@/modules/logic/function-app/components/scm/use-scm";
import { isRunningDeploy, useDeployRecord, useDeploys } from "@/modules/logic/function-app/hooks/use-deploys";
import { deploySteps } from "@/modules/logic/function-app/utils/deploy-steps";
import type { IDeployEntry } from "@/modules/logic/function-app/types/function-app.types";

/** How often the running deploy's steps are read for the header button and the status bar. */
const STEP_POLL_MS = 3_000;
/** How long the header button and the status bar keep the result of a deploy that just ended. */
export const RESULT_SHOWN_MS = 120_000;

/** True until `windowMs` after `iso` (the time something ended). */
const useIsRecent = (iso: string | null | undefined, windowMs: number) => {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    if (!iso) return undefined;
    const left = Date.parse(iso) + windowMs - Date.now();
    if (left <= 0) return undefined;
    const timer = setTimeout(() => setNow(Date.now()), left + 50);
    return () => clearTimeout(timer);
  }, [iso, windowMs]);
  return !!iso && Date.parse(iso) + windowMs > now;
};

/** "v8" for a version in the loaded list, else its short commit id. */
export const useVersionName = () => {
  const { data: versions } = useVersions(VERSIONS_PAGE);
  const numbers = versionNumbers(versions?.items ?? [], versions?.totalCount ?? 0);
  return (commitId: string | null | undefined) => {
    const number = commitId ? numbers.get(commitId) : null;
    return number ? `v${number}` : shortId(commitId);
  };
};

export interface IDeployStatus {
  /** The deploy that runs now, if any. */
  running: IDeployEntry | null;
  /** The newest deploy when it ended less than two minutes ago, else null. */
  justEnded: IDeployEntry | null;
  /** Current step (1-based) and the number of steps of the running deploy. */
  index: number;
  total: number;
  /** Name of the current step, e.g. "Build image". */
  stepName: string;
  /** Name of the step a just-ended deploy stopped at ("" when unknown or not failed). */
  failedStepName: string;
  /** Milliseconds a just-ended deploy took. */
  tookMs: number;
  /** Progress 0-100 of the running deploy. */
  percent: number;
  versionName: (commitId: string | null | undefined) => string;
}

/**
 * What the header button and the status bar show about deploys: the running deploy with its current step (read from the
 * deploy record, shared through the query cache) and, for two minutes after it ends, its result.
 */
export const useDeployStatus = (): IDeployStatus => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: deploys } = useDeploys(1);
  const versionName = useVersionName();
  const newest = deploys?.items[0] ?? null;
  const running = deploys?.items.find(isRunningDeploy) ?? null;
  const recent = useIsRecent(newest && !isRunningDeploy(newest) ? newest.finishedAt : null, RESULT_SHOWN_MS);
  const justEnded = !running && recent ? newest : null;
  const shown = running ?? justEnded;
  const { data: record } = useDeployRecord(shown?.deployId, { refetchInterval: running ? STEP_POLL_MS : false });

  const steps = deploySteps(record);
  const { at, percent } = progressOf(steps);
  const step = steps[Math.max(0, at)];
  const failed = steps.find((item) => item.state === "failed");
  const tookMs = justEnded?.finishedAt ? Math.max(0, Date.parse(justEnded.finishedAt) - Date.parse(justEnded.requestedAt)) : 0;

  return {
    running,
    justEnded,
    index: Math.max(0, at) + 1,
    total: steps.length,
    stepName: step ? t(STEP_KEYS[step.key]) : "",
    failedStepName: failed ? t(STEP_KEYS[failed.key]) : "",
    tookMs,
    percent,
    versionName,
  };
};

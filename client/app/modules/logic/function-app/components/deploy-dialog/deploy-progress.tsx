import { useT } from "@seliseblocks/genesis-os";
import { Rocket } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui-kits/dialog/dialog";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { DeployProblems, DeployWarnings } from "@/modules/logic/function-app/components/deploy-dialog/deploy-problems";
import { ReportRemoved } from "@/modules/logic/function-app/components/deploy-dialog/report-removed";
import { DeployStepsList, STEP_KEYS } from "@/modules/logic/function-app/components/deploy-dialog/deploy-steps-list";
import { useVersionInfo } from "@/modules/logic/function-app/components/deploy-dialog/use-deploy-review";
import { authorName } from "@/modules/logic/function-app/components/scm/scm-logic";
import { showVersions } from "@/modules/logic/function-app/components/scm/scm-open";
import { deploySteps, type DeployOutcome, type IDeployStep } from "@/modules/logic/function-app/utils/deploy-steps";
import { useElapsed } from "@/modules/logic/function-app/hooks/use-elapsed";
import { formatDuration } from "@/modules/logic/lib/format";
import { CancelDeployButton, WaitingNote } from "@/modules/logic/function-app/components/deploy-dialog/deploy-queue";
import type { IDeployRecord } from "@/modules/logic/function-app/types/function-app.types";

/** How far the deploy got: steps done (or the step it stopped at) out of all steps. */
export const progressOf = (steps: readonly IDeployStep[]) => {
  const done = steps.filter((step) => step.state === "done").length;
  const at = steps.findIndex((step) => step.state === "running" || step.state === "failed");
  return { done, at, percent: Math.round((done / Math.max(1, steps.length)) * 100) };
};

const BAR_COLOR: Record<DeployOutcome, string> = { running: "bg-primary", succeeded: "bg-success", failed: "bg-error", cancelled: "bg-muted-foreground" };

const ProgressLine = ({ steps, outcome }: Readonly<{ steps: IDeployStep[]; outcome: DeployOutcome }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { at, percent } = progressOf(steps);
  const step = steps[at];
  let label = t("SCM.STEPS_DONE", { total: steps.length });
  if (outcome === "failed") label = t("SCM.STOPPED_AT", { index: at + 1, total: steps.length });
  else if (outcome === "running" && step) label = t("SCM.STEP_OF", { index: at + 1, total: steps.length, name: t(STEP_KEYS[step.key]) });
  const shown = outcome === "succeeded" ? 100 : percent;
  return (
    <div className="flex flex-col gap-1.5">
      <div className="flex justify-between text-xs font-medium">
        <span>{label}</span>
        <span>{shown}%</span>
      </div>
      <progress className="sr-only" value={shown} max={100} aria-label={label} />
      <div className="h-1.5 overflow-hidden rounded-full bg-muted" aria-hidden="true">
        <div className={cn("h-full rounded-full transition-all", BAR_COLOR[outcome])} style={{ width: `${shown}%` }} />
      </div>
    </div>
  );
};

interface IDeployProgressProps {
  commitId: string | null;
  record: IDeployRecord | null;
  outcome: DeployOutcome;
  /** The service has no such deploy (the record is gone): nothing more will come. */
  isMissing?: boolean;
  /** What was live when the deploy started: a failed deploy leaves it running. */
  previousLive: string | null;
  onDeployAgain: () => void;
  onClose: () => void;
}

/** Step 2 of a deploy: the steps with a progress line, then "vN is live" or "Deploy failed" with the fix. */
export const DeployProgress = ({ commitId, record, outcome, isMissing = false, previousLive, onDeployAgain, onClose }: Readonly<IDeployProgressProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const id = commitId ?? record?.commitId ?? null;
  const { commit, number } = useVersionInfo(id);
  const previous = useVersionInfo(previousLive);
  const steps = deploySteps(record);
  const elapsed = useElapsed(record?.createdAt, outcome === "running");
  const name = number ? `v${number}` : shortId(id);
  const took = record ? Math.max(0, Date.parse(record.updatedAt) - Date.parse(record.createdAt)) : elapsed;

  const title = () => {
    if (outcome === "succeeded") return t("SCM.LIVE_NOW", { name });
    if (outcome === "failed") return t("SCM.DEPLOY_FAILED");
    if (outcome === "cancelled") return t("DEPLOY.CANCELLED_TITLE");
    return t("SCM.DEPLOYING", { name });
  };
  const description = () => {
    if (outcome === "succeeded") return t("SCM.TOOK", { time: formatDuration(took) });
    if (outcome === "running") return t("SCM.KEEPS_RUNNING");
    if (outcome === "cancelled") return t("DEPLOY.CANCELLED_NOTE");
    if (!previousLive) return t("SCM.FAILED_NOTHING_LIVE");
    return t("SCM.FAILED_STILL_LIVE", { name: previous.number ? `v${previous.number}` : shortId(previousLive) });
  };
  const viewVersion = () => {
    onClose();
    showVersions(id);
  };

  return (
    <>
      <DialogHeader>
        <DialogTitle>{title()}</DialogTitle>
        <DialogDescription>{description()}</DialogDescription>
      </DialogHeader>

      <div className="flex items-center gap-2 rounded-md border bg-muted/40 px-3 py-2 text-xs">
        <Rocket className="h-3.5 w-3.5 shrink-0" />
        <span className="min-w-0 flex-1 truncate font-medium">
          {name}
          {commit?.message ? ` · ${commit.message}` : ""}
        </span>
        {commit && (
          <span className="shrink-0 text-medium-emphasis">
            {t("SCM.FILES_BY", { count: commit.fileCount, author: authorName(commit.authorEmail, commit.authorId) })}
          </span>
        )}
      </div>

      {record?.trimmed ? (
        <ReportRemoved />
      ) : (
        <>
          <ProgressLine steps={steps} outcome={outcome} />
          <WaitingNote record={record} />

          <div className="flex flex-col gap-2">
            <p className="text-sm font-medium">{t("DEPLOY.STEPS")}</p>
            <DeployStepsList steps={steps} />
          </div>
        </>
      )}

      {isMissing && <p role="alert" className="text-sm text-error">{t("SCM.DEPLOY_NOT_FOUND")}</p>}
      {outcome === "failed" && <DeployProblems record={record} onClose={onClose} />}
      {outcome !== "failed" && <DeployWarnings record={record} onClose={onClose} />}
      {outcome === "succeeded" && <p className="text-xs text-medium-emphasis">{t("SCM.SUCCESS_NOTE")}</p>}

      <DialogFooter className="sticky -bottom-6 -mx-6 -mb-6 items-center border-t bg-background px-6 pb-6 pt-3">
        {outcome === "running" && <CancelDeployButton record={record} inFooter />}
        {outcome !== "running" && id && (
          <button type="button" className="mr-auto text-xs font-semibold text-primary hover:underline" onClick={viewVersion}>
            {t("SCM.VIEW_VERSION")}
          </button>
        )}
        {(outcome === "failed" || outcome === "cancelled") && (
          <Button variant="outline" className="gap-1.5" onClick={onDeployAgain}>
            <Rocket className="h-4 w-4" />
            <span>{t("SCM.DEPLOY_AGAIN")}</span>
          </Button>
        )}
        {outcome === "succeeded" ? (
          <Button onClick={onClose}>{t("DEPLOY.DONE")}</Button>
        ) : (
          <Button variant="outline" onClick={onClose}>
            {t("DEPLOY.CLOSE")}
          </Button>
        )}
      </DialogFooter>
    </>
  );
};

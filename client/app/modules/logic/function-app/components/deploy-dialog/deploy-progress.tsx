import { useEffect, useState } from "react";
import { useNavigate } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { FileText, Package, Rocket, XCircle } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui-kits/dialog/dialog";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { openFile } from "@/modules/logic/function-app/components/workbench/extensions";
import { DeployStepsList, STEP_KEYS } from "@/modules/logic/function-app/components/deploy-dialog/deploy-steps-list";
import { useVersionInfo } from "@/modules/logic/function-app/components/deploy-dialog/use-deploy-review";
import { authorName } from "@/modules/logic/function-app/components/scm/scm-logic";
import { showVersions } from "@/modules/logic/function-app/components/scm/scm-open";
import { deployFailure, fileOfFinding } from "@/modules/logic/function-app/utils/deploy-failure";
import { deploySteps, type DeployOutcome, type IDeployStep } from "@/modules/logic/function-app/utils/deploy-steps";
import { formatDuration } from "@/modules/logic/functions/utils/format";
import type { IDeployRecord } from "@/modules/logic/function-app/types/function-app.types";

/** Milliseconds since the deploy started, ticking while it runs. */
const useElapsed = (startedAt: string | undefined, running: boolean) => {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    if (!running) return undefined;
    const timer = setInterval(() => setNow(Date.now()), 1000);
    return () => clearInterval(timer);
  }, [running]);
  return startedAt ? Math.max(0, now - Date.parse(startedAt)) : 0;
};

/** How far the deploy got: steps done (or the step it stopped at) out of all steps. */
export const progressOf = (steps: readonly IDeployStep[]) => {
  const done = steps.filter((step) => step.state === "done").length;
  const at = steps.findIndex((step) => step.state === "running" || step.state === "failed");
  return { done, at, percent: Math.round((done / Math.max(1, steps.length)) * 100) };
};

const BAR_COLOR: Record<DeployOutcome, string> = { running: "bg-primary", succeeded: "bg-success", failed: "bg-error" };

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

/** The first problem of a failed deploy in plain words, with what to do and the button that does it. */
const FailureCard = ({ record, onClose }: Readonly<{ record: IDeployRecord | null; onClose: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const navigate = useNavigate();
  const scoped = useScopedPath();
  const { titleKey, finding, action } = deployFailure(record);
  const file = fileOfFinding(finding);
  return (
    <div className="flex gap-2.5 rounded-md border border-red-200 bg-red-50 px-4 py-3 text-sm text-red-800">
      <XCircle className="mt-0.5 h-4 w-4 shrink-0" />
      <div className="flex min-w-0 flex-col gap-1.5">
        <p className="font-semibold">{t(titleKey)}</p>
        {finding?.message && <p>{finding.message}</p>}
        {finding?.fix && (
          <p>
            <strong>{t("SCM.FIX_LABEL")}</strong> <span>{finding.fix}</span>
          </p>
        )}
        <div className="flex flex-wrap items-center gap-2">
          {action === "packages" && (
            <Button
              size="sm"
              className="gap-1.5"
              onClick={() => {
                onClose();
                navigate(scoped(FUNCTION_APP_ROUTES.PACKAGES));
              }}
            >
              <Package className="h-4 w-4" />
              <span>{t("SCM.OPEN_PACKAGES")}</span>
            </Button>
          )}
          {action === "file" && file && (
            <Button
              size="sm"
              className="gap-1.5"
              onClick={() => {
                onClose();
                openFile(file);
              }}
            >
              <FileText className="h-4 w-4" />
              <span>{t("SCM.OPEN_FILE_NAMED", { name: file })}</span>
            </Button>
          )}
          {finding?.code && <code className="text-xs">{t("SCM.CODE", { code: finding.code })}</code>}
        </div>
      </div>
    </div>
  );
};

interface IDeployProgressProps {
  commitId: string | null;
  record: IDeployRecord | null;
  outcome: DeployOutcome;
  /** What was live when the deploy started: a failed deploy leaves it running. */
  previousLive: string | null;
  onDeployAgain: () => void;
  onClose: () => void;
}

/** Step 2 of a deploy: the steps with a progress line, then "vN is live" or "Deploy failed" with the fix. */
export const DeployProgress = ({ commitId, record, outcome, previousLive, onDeployAgain, onClose }: Readonly<IDeployProgressProps>) => {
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
    return t("SCM.DEPLOYING", { name });
  };
  const description = () => {
    if (outcome === "succeeded") return t("SCM.TOOK", { time: formatDuration(took) });
    if (outcome === "running") return t("SCM.KEEPS_RUNNING");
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

      <ProgressLine steps={steps} outcome={outcome} />

      <div className="flex flex-col gap-2">
        <p className="text-sm font-medium">{t("DEPLOY.STEPS")}</p>
        <DeployStepsList steps={steps} />
      </div>

      {outcome === "failed" && <FailureCard record={record} onClose={onClose} />}
      {outcome === "succeeded" && <p className="text-xs text-medium-emphasis">{t("SCM.SUCCESS_NOTE")}</p>}

      <DialogFooter className="items-center">
        {outcome !== "running" && id && (
          <button type="button" className="mr-auto text-xs font-semibold text-primary hover:underline" onClick={viewVersion}>
            {t("SCM.VIEW_VERSION")}
          </button>
        )}
        {outcome === "failed" && (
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

import { useState, type ReactNode } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { Button } from "@/components/ui-kits/button/button";
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui-kits/popover/popover";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { FindingRow } from "@/modules/logic/function-app/components/deploy-dialog/deploy-problems";
import { progressOf } from "@/modules/logic/function-app/components/deploy-dialog/deploy-progress";
import { useElapsed } from "@/modules/logic/function-app/hooks/use-elapsed";
import { useDeployDialog } from "@/modules/logic/function-app/components/deploy-dialog/deploy-store";
import { DeployStepsList } from "@/modules/logic/function-app/components/deploy-dialog/deploy-steps-list";
import { ReportRemoved } from "@/modules/logic/function-app/components/deploy-dialog/report-removed";
import { CancelDeployButton, WaitingNote } from "@/modules/logic/function-app/components/deploy-dialog/deploy-queue";
import { useDeployProgress } from "@/modules/logic/function-app/hooks/use-deploy-progress";
import { useVersionName } from "@/modules/logic/function-app/hooks/use-deploy-status";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { deployProblems, deploySteps, type DeployOutcome } from "@/modules/logic/function-app/utils/deploy-steps";
import { formatDuration } from "@/modules/logic/lib/format";

export interface IDeployRef {
  deployId: string;
  commitId: string | null;
}

interface IPanelProps extends IDeployRef {
  onOpenFull: () => void;
  onClose: () => void;
}

const BAR_COLOR: Record<DeployOutcome, string> = { running: "bg-primary", succeeded: "bg-success", failed: "bg-error", cancelled: "bg-muted-foreground" };

/** The small steps panel of one deploy: title and time, progress, the five step groups, the first problem and the way to the full view. */
export const DeployStepsPanel = ({ deployId, commitId, onOpenFull, onClose }: Readonly<IPanelProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { record, outcome, isMissing } = useDeployProgress(deployId);
  const { data: settings } = useFunctionAppSettings();
  const versionName = useVersionName();
  const steps = deploySteps(record);
  const { percent } = progressOf(steps);
  const elapsed = useElapsed(record?.createdAt, outcome === "running");
  const took = record && outcome !== "running" ? Math.max(0, Date.parse(record.updatedAt) - Date.parse(record.createdAt)) : elapsed;
  const name = versionName(commitId ?? record?.commitId);
  const shown = outcome === "succeeded" ? 100 : percent;
  const problem = outcome === "failed" ? deployProblems(record)[0] : undefined;
  const live = settings?.deployedCommitId && settings.deployedCommitId !== (commitId ?? record?.commitId) ? versionName(settings.deployedCommitId) : null;

  let title = t("SCM.DEPLOYING", { name });
  if (outcome === "succeeded") title = t("SCM.LIVE_NOW", { name });
  else if (outcome === "failed") title = t("SCM.DEPLOY_FAILED");
  else if (outcome === "cancelled") title = t("DEPLOY.CANCELLED_TITLE");

  return (
    <div className="flex flex-col gap-3" data-testid="deploy-steps-panel">
      <div className="flex items-baseline justify-between gap-2">
        <p className="text-sm font-semibold">{title}</p>
        <span className="text-xs text-medium-emphasis">{formatDuration(took)}</span>
      </div>
      {record?.trimmed ? (
        <ReportRemoved />
      ) : (
        <>
          <progress className="sr-only" value={shown} max={100} aria-label={title} />
          <div className="h-1.5 overflow-hidden rounded-full bg-muted" aria-hidden="true">
            <div className={`h-full rounded-full transition-all ${BAR_COLOR[outcome]}`} style={{ width: `${shown}%` }} />
          </div>
          <DeployStepsList steps={steps} grouped />
          <WaitingNote record={record} />
        </>
      )}
      {isMissing && <p role="alert" className="text-xs text-error">{t("SCM.DEPLOY_NOT_FOUND")}</p>}
      {problem && (
        <ul className="rounded-md border border-red-200 bg-red-50 px-3 py-2 text-xs text-red-800">
          <FindingRow finding={problem} tone="error" onClose={onClose} />
        </ul>
      )}
      {outcome === "running" && live && <p className="text-xs text-medium-emphasis">{t("DEPLOY.LIVE_KEEPS_RUNNING", { live, name })}</p>}
      {outcome === "running" && <CancelDeployButton record={record} />}
      <Button variant="link" size="sm" className="h-auto self-start p-0 text-xs" onClick={onOpenFull}>
        {t("DEPLOY.OPEN_FULL_VIEW")}
      </Button>
    </div>
  );
};

interface IPopoverProps {
  deploy: IDeployRef | null;
  /** Side of the trigger the panel opens on (header: bottom, status bar: top). */
  side?: "top" | "bottom";
  /** The trigger button; it becomes the popover's trigger. */
  children: ReactNode;
}

/** Wraps a button: a click shows the steps panel of `deploy`; Esc or a click outside closes it. */
export const DeployStepsPopover = ({ deploy, side = "bottom", children }: Readonly<IPopoverProps>) => {
  const [open, setOpen] = useState(false);
  const openDialog = useDeployDialog((state) => state.open);
  return (
    <Popover open={open && !!deploy} onOpenChange={setOpen}>
      <PopoverTrigger asChild>{children}</PopoverTrigger>
      <PopoverContent align="end" side={side} className="w-[360px] max-w-[calc(100vw-2rem)]">
        {deploy && (
          <DeployStepsPanel
            key={deploy.deployId}
            {...deploy}
            onClose={() => setOpen(false)}
            onOpenFull={() => {
              setOpen(false);
              openDialog({ ...deploy, readOnly: true });
            }}
          />
        )}
      </PopoverContent>
    </Popover>
  );
};

import { useEffect, useRef, useState } from "react";
import { useNavigate } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { Loader2 } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui-kits/dialog/dialog";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { EnvBadge, useEnvironmentName } from "@/modules/logic/function-app/components/app-status-line/app-status-line";
import { DeployStepsList } from "@/modules/logic/function-app/components/deploy-dialog/deploy-steps-list";
import { useDeployProgress } from "@/modules/logic/function-app/hooks/use-deploy-progress";
import { useRefreshAfterDeploy, useStartDeploy } from "@/modules/logic/function-app/hooks/use-deploys";
import { useCommit } from "@/modules/logic/function-app/hooks/use-workspace";
import { deployProblems, deploySteps, isPackageProblem, type DeployOutcome } from "@/modules/logic/function-app/utils/deploy-steps";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { withCode } from "@/modules/logic/function-app/utils/rich";
import { formatDuration } from "@/modules/logic/functions/utils/format";
import type { IBuildFinding } from "@/modules/logic/function-app/types/function-app.types";

const TITLE_KEY: Record<DeployOutcome, string> = {
  running: "DEPLOY.TITLE_RUNNING",
  succeeded: "DEPLOY.TITLE_SUCCEEDED",
  failed: "DEPLOY.TITLE_FAILED",
};

/** Seconds since the deploy started, ticking while it runs. */
const useElapsed = (startedAt: string | undefined, running: boolean) => {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    if (!running) return undefined;
    const timer = setInterval(() => setNow(Date.now()), 1000);
    return () => clearInterval(timer);
  }, [running]);
  return startedAt ? Math.max(0, now - Date.parse(startedAt)) : 0;
};

const Problem = ({ finding, onOpenPackages }: { finding: IBuildFinding; onOpenPackages: () => void }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <div className="flex flex-col gap-1.5 rounded-md border border-red-200 bg-red-50 px-4 py-3 text-sm">
      <code className="font-mono text-xs font-semibold text-red-800">
        {finding.code}
        {finding.where ? ` · ${finding.where}` : ""}
      </code>
      <p className="text-high-emphasis">{finding.message}</p>
      {finding.fix && <p className="text-medium-emphasis">{t("DEPLOY.FIX", { fix: finding.fix })}</p>}
      {isPackageProblem(finding.code) && (
        <div>
          <Button size="sm" variant="outline" className="h-8" onClick={onOpenPackages}>
            {t("DEPLOY.OPEN_PACKAGES")}
          </Button>
        </div>
      )}
    </div>
  );
};

/**
 * Deploys one commit and follows it: steps, time, and on failure the problems with their fix. Closing the dialog
 * does not stop the deploy.
 */
interface IDeployDialogProps {
  commitId: string;
  /** What was live when the deploy started: a failed deploy leaves it running. */
  previousLive: string | null;
  /** Follow a deploy that is already running (after a reload) instead of starting one. */
  runningDeployId?: string | null;
  onClose: () => void;
}

export const DeployDialog = ({ commitId, previousLive, runningDeployId = null, onClose }: IDeployDialogProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const navigate = useNavigate();
  const scoped = useScopedPath();
  const environment = useEnvironmentName();
  const start = useStartDeploy();
  const refreshAfterDeploy = useRefreshAfterDeploy();
  const { data: commit } = useCommit(commitId);
  const [deployId, setDeployId] = useState<string | null>(runningDeployId);
  const [startError, setStartError] = useState<string | null>(null);
  const startedFor = useRef<string | null>(null);

  const { record, outcome } = useDeployProgress(deployId);
  const elapsed = useElapsed(record?.createdAt, outcome === "running");
  const problems = deployProblems(record);

  useEffect(() => {
    if (runningDeployId || startedFor.current === commitId) return;
    startedFor.current = commitId;
    start
      .mutateAsync(commitId)
      .then((entry) => setDeployId(entry.deployId))
      .catch((error: unknown) => setStartError(errorInfo(error).message ?? t("DEPLOY.START_FAILED")));
  }, [commitId, runningDeployId, start, t]);

  // The live commit, deploy list and status change once the deploy is over: refresh them once.
  const refreshedFor = useRef<DeployOutcome>("running");
  useEffect(() => {
    if (outcome === "running" || refreshedFor.current === outcome) return;
    refreshedFor.current = outcome;
    refreshAfterDeploy().catch(() => undefined);
  }, [outcome, refreshAfterDeploy]);

  const openPackages = () => {
    onClose();
    navigate(scoped(FUNCTION_APP_ROUTES.PACKAGES));
  };

  const description = () => {
    if (startError) return startError;
    if (outcome === "failed") {
      return previousLive
        ? withCode(t("DEPLOY.FAILED_TEXT", { commit: shortId(previousLive) }))
        : t("DEPLOY.FAILED_TEXT_FIRST");
    }
    if (outcome === "succeeded") return withCode(t("DEPLOY.SUCCEEDED_TEXT", { commit: shortId(commitId), time: formatDuration(elapsed) }));
    return withCode(t("DEPLOY.RUNNING_TEXT", { commit: shortId(commitId), time: formatDuration(elapsed) }));
  };

  return (
    <Dialog open onOpenChange={(open) => !open && onClose()}>
      <DialogContent className="max-w-2xl">
        <DialogHeader>
          <DialogTitle className="flex items-center gap-2">
            {outcome === "running" && !startError && <Loader2 className="h-4 w-4 animate-spin text-primary" />}
            {startError ? t("DEPLOY.TITLE_NOT_STARTED") : t(TITLE_KEY[outcome], { environment })}
          </DialogTitle>
          <DialogDescription>{description()}</DialogDescription>
        </DialogHeader>

        <div className="grid gap-3 sm:grid-cols-2">
          <div className="space-y-1">
            <p className="text-xs font-semibold text-medium-emphasis">{t("DEPLOY.ENVIRONMENT")}</p>
            <div className="flex h-9 items-center gap-2 rounded-md border px-3 text-sm">
              <EnvBadge />
            </div>
          </div>
          <div className="space-y-1">
            <p className="text-xs font-semibold text-medium-emphasis">{t("DEPLOY.COMMIT")}</p>
            <div className="flex h-9 items-center gap-2 rounded-md border px-3 text-sm">
              <code className="font-mono font-semibold text-primary">{shortId(commitId)}</code>
              <span className="truncate text-medium-emphasis">{commit?.message}</span>
            </div>
          </div>
        </div>

        <div className="space-y-2">
          <p className="text-xs font-semibold text-medium-emphasis">{t("DEPLOY.STEPS")}</p>
          <DeployStepsList steps={deploySteps(record)} />
        </div>

        {outcome === "failed" && problems.map((finding) => (
          <Problem key={`${finding.code}-${finding.where}`} finding={finding} onOpenPackages={openPackages} />
        ))}

        <DialogFooter>
          {outcome === "succeeded" ? (
            <>
              <Button variant="outline" onClick={() => navigate(scoped(FUNCTION_APP_ROUTES.DASHBOARD))}>
                {t("DEPLOY.OPEN_DASHBOARD")}
              </Button>
              <Button onClick={onClose}>{t("DEPLOY.DONE")}</Button>
            </>
          ) : (
            <Button variant="outline" onClick={onClose}>
              {t("DEPLOY.CLOSE")}
            </Button>
          )}
        </DialogFooter>
        {outcome === "running" && !startError && <p className="text-xs text-medium-emphasis">{t("DEPLOY.KEEPS_RUNNING")}</p>}
      </DialogContent>
    </Dialog>
  );
};

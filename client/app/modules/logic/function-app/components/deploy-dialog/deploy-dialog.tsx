import { useEffect, useRef, useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { Dialog, DialogContent } from "@/components/ui-kits/dialog/dialog";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { DeployReview } from "@/modules/logic/function-app/components/deploy-dialog/deploy-review";
import { DeployProgress } from "@/modules/logic/function-app/components/deploy-dialog/deploy-progress";
import { useDeployDialog, useDeployLimit } from "@/modules/logic/function-app/components/deploy-dialog/deploy-store";
import { FnServiceError } from "@/modules/logic/function-app/services/fn-service.client";
import type { IActiveDeploy } from "@/modules/logic/function-app/types/function-app.types";
import { useFollowDeploy } from "@/modules/logic/function-app/hooks/use-deploy-result";
import { useStartDeploy } from "@/modules/logic/function-app/hooks/use-deploys";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { scmErrorMessage } from "@/modules/logic/function-app/components/scm/scm-errors";
import { useVersions, VERSIONS_PAGE } from "@/modules/logic/function-app/components/scm/use-scm";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";

/** The fn service's own check: a Private function's permission is not in IAM (FN_PERMISSION_MISSING). */
const PERMISSION_MISSING = "FN_PERMISSION_MISSING";
/** Another deploy of the project runs (409); the answer names it. */
const IN_PROGRESS = "FN_DEPLOY_IN_PROGRESS";
/** The project started its builds for the hour (429, Retry-After). */
const RATE_LIMIT = "FN_DEPLOY_RATE_LIMIT";

/** The running deploy a refused start names, if any. */
export const blockingDeploy = (error: unknown): IActiveDeploy | null =>
  error instanceof FnServiceError && error.errors.code === IN_PROGRESS ? (error.activeDeploy ?? null) : null;

/** Keeps the builds-per-hour limit so the Deploy button explains it until it ends. */
const rememberLimit = (error: unknown) => {
  if (!(error instanceof FnServiceError) || error.errors.code !== RATE_LIMIT) return;
  useDeployLimit.getState().limit(Date.now() + (error.retryAfterSeconds ?? 60) * 1000, error.errors.message);
};

type Translate = (key: string, options?: Record<string, string | number>) => string;

export const startErrorText = (error: unknown, t: Translate) => {
  const info = errorInfo(error);
  if (info.code === PERMISSION_MISSING) return t("DEPLOY.PERMISSION_MISSING_SERVER", { details: info.message ?? "" });
  return scmErrorMessage(error, t("DEPLOY.START_FAILED"));
};

interface IDeployDialogProps {
  /** The version picked first; none = the newest saved version. */
  commitId?: string | null;
  /** What was live before (older callers pass it); the settings are used when it is not given. */
  previousLive?: string | null;
  /** Follow a deploy that already runs instead of reviewing one. */
  runningDeployId?: string | null;
  /** Start the deploy of `commitId` at once ("Deploy again"). */
  start?: boolean;
  /** `runningDeployId` is a finished deploy shown to look at: do not record its result again. */
  readOnly?: boolean;
  onClose: () => void;
}

/**
 * The deploy dialog (OS style): review a saved version, then follow its steps to "live" or to the failure and its fix.
 * Closing it never stops a running deploy; "Deploy again" starts the same version once more.
 */
export const DeployDialog = ({ commitId = null, previousLive, runningDeployId = null, start = false, readOnly = false, onClose }: Readonly<IDeployDialogProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const startDeploy = useStartDeploy();
  const { data: settings } = useFunctionAppSettings();
  const { data: versions } = useVersions(VERSIONS_PAGE);
  const [picked, setPicked] = useState<string | null>(commitId);
  const [deployId, setDeployId] = useState<string | null>(runningDeployId);
  const [startError, setStartError] = useState<string | null>(null);
  const [busy, setBusy] = useState<IActiveDeploy | null>(null);
  const openDialog = useDeployDialog((state) => state.open);
  const [liveBefore, setLiveBefore] = useState<string | null>(previousLive ?? null);
  const autoStarted = useRef(false);
  // When it is over: a success is recorded in OS (live commit, lockfile), then the screens read again.
  const { record, outcome, isMissing } = useFollowDeploy(deployId, !(readOnly && deployId === runningDeployId));

  const selected = picked ?? versions?.items[0]?.id ?? null;

  const run = async (id: string | null) => {
    if (!id) return;
    setStartError(null);
    setBusy(null);
    setLiveBefore(previousLive ?? settings?.deployedCommitId ?? null);
    try {
      const entry = await startDeploy.mutateAsync(id);
      setPicked(id);
      setDeployId(entry.deployId);
    } catch (error) {
      setDeployId(null);
      rememberLimit(error);
      const blocking = blockingDeploy(error);
      setBusy(blocking);
      setStartError(blocking ? null : startErrorText(error, t));
    }
  };

  // The latest `run` for the one automatic start ("Deploy again" from outside the dialog).
  const latestRun = useRef(run);
  useEffect(() => {
    latestRun.current = run;
  });
  useEffect(() => {
    if (!start || autoStarted.current || !commitId || runningDeployId) return;
    autoStarted.current = true;
    latestRun.current(commitId).catch(() => undefined);
  }, [start, commitId, runningDeployId]);

  const showProgress = deployId !== null;

  return (
    <Dialog open onOpenChange={(open) => !open && onClose()}>
      <DialogContent className={cn("max-w-xl grid-cols-[minmax(0,1fr)]", showProgress && "flex max-h-[85vh] flex-col overflow-y-auto")}>
        {showProgress ? (
          <DeployProgress
            commitId={picked}
            record={record}
            outcome={outcome}
            isMissing={isMissing}
            previousLive={liveBefore}
            onDeployAgain={() => run(picked ?? record?.commitId ?? null)}
            onClose={onClose}
          />
        ) : (
          <DeployReview
            commitId={selected}
            onCommitChange={setPicked}
            onDeploy={() => run(selected)}
            onClose={onClose}
            isStarting={startDeploy.isPending}
            startError={startError}
            busy={busy}
            onOpenRunning={(active) => openDialog({ deployId: active.deployId, commitId: active.commitId ?? null, readOnly: true })}
          />
        )}
      </DialogContent>
    </Dialog>
  );
};

/** Renders the dialog the deploy store asks for (one at a time). */
export const DeployDialogHost = () => {
  const { request, close } = useDeployDialog();
  if (!request) return null;
  const key = `${request.deployId ?? ""}-${request.commitId ?? ""}-${request.start ? "start" : "review"}`;
  return (
    <DeployDialog
      key={key}
      commitId={request.commitId}
      runningDeployId={request.deployId}
      start={request.start}
      readOnly={request.readOnly}
      onClose={close}
    />
  );
};

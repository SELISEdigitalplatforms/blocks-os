import { useEffect, useRef, useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { Dialog, DialogContent } from "@/components/ui-kits/dialog/dialog";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { DeployReview } from "@/modules/logic/function-app/components/deploy-dialog/deploy-review";
import { DeployProgress } from "@/modules/logic/function-app/components/deploy-dialog/deploy-progress";
import { useDeployDialog } from "@/modules/logic/function-app/components/deploy-dialog/deploy-store";
import { useDeployProgress } from "@/modules/logic/function-app/hooks/use-deploy-progress";
import { useRefreshAfterDeploy, useStartDeploy } from "@/modules/logic/function-app/hooks/use-deploys";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { scmErrorMessage } from "@/modules/logic/function-app/components/scm/scm-errors";
import { useVersions, VERSIONS_PAGE } from "@/modules/logic/function-app/components/scm/use-scm";
import type { DeployOutcome } from "@/modules/logic/function-app/utils/deploy-steps";

interface IDeployDialogProps {
  /** The version picked first; none = the newest saved version. */
  commitId?: string | null;
  /** What was live before (older callers pass it); the settings are used when it is not given. */
  previousLive?: string | null;
  /** Follow a deploy that already runs instead of reviewing one. */
  runningDeployId?: string | null;
  /** Start the deploy of `commitId` at once ("Deploy again"). */
  start?: boolean;
  onClose: () => void;
}

/** Refreshes the live version, deploy list and status once, when the deploy is over. */
const useRefreshWhenOver = (outcome: DeployOutcome, deployId: string | null) => {
  const refreshAfterDeploy = useRefreshAfterDeploy();
  const refreshedFor = useRef<string | null>(null);
  useEffect(() => {
    if (outcome === "running" || !deployId || refreshedFor.current === deployId) return;
    refreshedFor.current = deployId;
    refreshAfterDeploy().catch(() => undefined);
  }, [outcome, deployId, refreshAfterDeploy]);
};

/**
 * The deploy dialog (OS style): review a saved version, then follow its steps to "live" or to the failure and its fix.
 * Closing it never stops a running deploy; "Deploy again" starts the same version once more.
 */
export const DeployDialog = ({ commitId = null, previousLive, runningDeployId = null, start = false, onClose }: Readonly<IDeployDialogProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const startDeploy = useStartDeploy();
  const { data: settings } = useFunctionAppSettings();
  const { data: versions } = useVersions(VERSIONS_PAGE);
  const [picked, setPicked] = useState<string | null>(commitId);
  const [deployId, setDeployId] = useState<string | null>(runningDeployId);
  const [startError, setStartError] = useState<string | null>(null);
  const [liveBefore, setLiveBefore] = useState<string | null>(previousLive ?? null);
  const autoStarted = useRef(false);
  const { record, outcome, isMissing } = useDeployProgress(deployId);
  useRefreshWhenOver(outcome, deployId);

  const selected = picked ?? versions?.items[0]?.id ?? null;

  const run = async (id: string | null) => {
    if (!id) return;
    setStartError(null);
    setLiveBefore(previousLive ?? settings?.deployedCommitId ?? null);
    try {
      const entry = await startDeploy.mutateAsync(id);
      setPicked(id);
      setDeployId(entry.deployId);
    } catch (error) {
      setDeployId(null);
      setStartError(scmErrorMessage(error, t("DEPLOY.START_FAILED")));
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
      <DialogContent className="max-w-xl">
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
      onClose={close}
    />
  );
};

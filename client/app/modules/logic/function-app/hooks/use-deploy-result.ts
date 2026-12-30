import { useCallback, useEffect, useRef } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { showErrorToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useDeployProgress } from "@/modules/logic/function-app/hooks/use-deploy-progress";
import { useRefreshAfterDeploy } from "@/modules/logic/function-app/hooks/use-deploys";
import { deployToCatchUp, recordDeployResult, type FinishedDeploy } from "@/modules/logic/function-app/services/deploy-result.service";
import type { IDeployEntry } from "@/modules/logic/function-app/types/function-app.types";

/** Records a finished deploy in OS (a success only), then reads the live version, deploy list and status again. */
export const useRecordDeployResult = () => {
  const refreshAfterDeploy = useRefreshAfterDeploy();
  return useCallback(
    async (deploy: FinishedDeploy) => {
      try {
        return await recordDeployResult(deploy);
      } finally {
        await refreshAfterDeploy();
      }
    },
    [refreshAfterDeploy],
  );
};

/**
 * Follows one deploy or rollback (`useDeployProgress`) and, once it is over, records it in OS once (live commit and
 * lockfile of a success; not when `shouldRecord` is false, a deploy opened only to look at it). A record that fails says so; the dashboard tries it again later (`useLiveCatchUp`).
 */
export const useFollowDeploy = (deployId: string | null, shouldRecord = true) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const progress = useDeployProgress(deployId);
  const record = useRecordDeployResult();
  const handled = useRef<string | null>(null);
  const finished = progress.outcome === "running" ? null : progress.record;

  useEffect(() => {
    if (!shouldRecord || !deployId || !finished || handled.current === deployId) return;
    handled.current = deployId;
    record(finished).catch(() => showErrorToast({ errors: t("DEPLOY.RECORD_FAILED") }));
  }, [deployId, finished, record, shouldRecord, t]);

  return progress;
};

/** Deploy ids this page session already tried to catch up (one try each, also when it is refused). */
const caughtUp = new Set<string>();

/**
 * Records the newest succeeded deploy OS has not recorded yet (the console that started it was closed before it
 * ended). `ready` = the deploys and settings are loaded and no deploy is running.
 */
export const useLiveCatchUp = (items: readonly IDeployEntry[], liveDeployId: string | null | undefined, ready: boolean) => {
  const record = useRecordDeployResult();
  const missing = ready ? deployToCatchUp(items, liveDeployId) : null;

  useEffect(() => {
    if (!missing || caughtUp.has(missing.deployId)) return;
    caughtUp.add(missing.deployId);
    record(missing).catch(() => undefined);
  }, [missing, record]);
};

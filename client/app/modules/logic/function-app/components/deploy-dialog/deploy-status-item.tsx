import { Check, CircleX, Loader2 } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { DeployStepsPopover } from "@/modules/logic/function-app/components/deploy-dialog/deploy-steps-panel";
import { useDeployStatus } from "@/modules/logic/function-app/hooks/use-deploy-status";
import { formatDuration } from "@/modules/logic/lib/format";

/**
 * Status bar: "Deploying v9 · Build image · 7/9" while a deploy runs, then for two minutes "v9 is live · 1 m 31 s" or
 * "v9 failed at Start check". A click opens the steps panel of that deploy.
 */
export const DeployStatusItem = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const status = useDeployStatus();
  const { running, justEnded } = status;
  const shown = running ?? justEnded;
  if (!shown) return null;

  const name = status.versionName(shown.commitId);
  let icon = <Loader2 className="h-3 w-3 animate-spin" />;
  let label = t("WORKBENCH.STATUS_DEPLOYING", { name, step: status.stepName, index: status.index, total: status.total });
  let tone = "";
  if (!running) {
    const ok = shown.status === "succeeded";
    icon = ok ? <Check className="h-3 w-3" /> : <CircleX className="h-3 w-3" />;
    tone = ok ? "text-success" : "text-error";
    if (ok) label = t("WORKBENCH.STATUS_DEPLOY_LIVE", { name, time: formatDuration(status.tookMs) });
    else label = t(status.failedStepName ? "WORKBENCH.STATUS_DEPLOY_FAILED" : "WORKBENCH.STATUS_DEPLOY_FAILED_PLAIN", { name, step: status.failedStepName });
  }

  return (
    <DeployStepsPopover deploy={{ deployId: shown.deployId, commitId: shown.commitId }} side="top">
      <button type="button" className={`wb-status-item ${tone}`} title={t("WORKBENCH.STATUS_DEPLOY_TIP")}>
        {icon}
        <span>{label}</span>
      </button>
    </DeployStepsPopover>
  );
};

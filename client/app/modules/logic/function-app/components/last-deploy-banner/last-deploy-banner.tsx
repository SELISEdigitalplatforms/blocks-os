import { Link } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { AlertTriangle } from "lucide-react";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { STEP_KEYS } from "@/modules/logic/function-app/components/deploy-dialog/deploy-steps-list";
import { useBuilds, useDeploys } from "@/modules/logic/function-app/hooks/use-deploys";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { failedStepOf } from "@/modules/logic/function-app/utils/deploy-history";
import { formatRelativeTime } from "@/modules/logic/functions/utils/format";

/** "Last deploy failed · Package check · 10 min ago — live still runs a41f9c2 · View details" while the newest deploy failed. */
export const LastDeployBanner = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const { data: deploys } = useDeploys();
  const { data: settings } = useFunctionAppSettings();
  const newest = deploys?.items[0];
  const failed = newest?.status === "failed" ? newest : null;
  const { data: builds } = useBuilds(10);
  if (!failed) return null;
  const step = failedStepOf(builds?.items.find((build) => build.deployId === failed.deployId));
  const parts = [t("BANNER.LAST_FAILED"), step ? t(STEP_KEYS[step]) : null, formatRelativeTime(failed.finishedAt ?? failed.requestedAt)].filter(Boolean);
  return (
    <div role="alert" className="flex flex-wrap items-center gap-2 rounded-md border border-red-200 bg-red-50 px-4 py-2.5 text-sm text-red-800">
      <AlertTriangle className="h-4 w-4 shrink-0" />
      <span className="font-medium">{parts.join(" · ")}</span>
      {settings?.deployedCommitId && (
        <span className="flex items-center gap-1 text-medium-emphasis">
          <span>{t("BANNER.LIVE_STILL")}</span>
          <code className="font-mono font-semibold text-primary">{shortId(settings.deployedCommitId)}</code>
        </span>
      )}
      <Link to={scoped(FUNCTION_APP_ROUTES.DEPLOY(failed.deployId))} className="ml-auto text-xs font-semibold text-primary hover:underline">
        {t("BANNER.VIEW_DETAILS")}
      </Link>
    </div>
  );
};

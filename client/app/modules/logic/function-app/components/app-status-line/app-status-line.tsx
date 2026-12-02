import { Link } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { useLastLiveDeploy } from "@/modules/logic/function-app/hooks/use-deploys";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { changeCount } from "@/modules/logic/function-app/utils/workspace";
import { formatRelativeTime } from "@/modules/logic/functions/utils/format";

/** "Live a41f9c2 · deployed 2 h ago · 4 changes not committed · Dashboard › · Playground ›". */
export const AppStatusLine = ({ links = true }: { links?: boolean }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const { data: settings } = useFunctionAppSettings();
  const { data: workspace } = useWorkspace();
  const lastLive = useLastLiveDeploy();
  const changes = changeCount(workspace);
  const deployed = settings?.deployedCommitId;

  return (
    <div className="mt-2 flex flex-wrap items-center gap-3 text-xs text-medium-emphasis">
      {deployed ? (
        <span className="flex items-center gap-1.5">
          <span className="h-2 w-2 rounded-full bg-success" />
          <span>{t("STATUS.LIVE")}</span>
          <code className="font-mono font-semibold text-primary">{shortId(deployed)}</code>
        </span>
      ) : (
        <span className="flex items-center gap-1.5">
          <span>{t("STATUS.NOTHING_DEPLOYED")}</span>
        </span>
      )}
      {deployed && lastLive && (
        <span>{t("STATUS.DEPLOYED_AGO", { ago: formatRelativeTime(lastLive.finishedAt ?? lastLive.requestedAt) })}</span>
      )}
      {changes > 0 && (
        <span className="flex items-center gap-1.5 font-medium text-warning-800">
          <span className="h-2 w-2 rounded-full bg-warning-800" />
          {t("STATUS.CHANGES_NOT_COMMITTED", { count: changes })}
        </span>
      )}
      {workspace?.behind && <span className="font-medium text-warning-800">{t("STATUS.BEHIND")}</span>}
      {links && (
        <>
          <Link to={scoped(FUNCTION_APP_ROUTES.DASHBOARD)} className="font-semibold text-primary hover:underline">
            {t("STATUS.DASHBOARD")}
          </Link>
          <Link to={scoped(FUNCTION_APP_ROUTES.PLAYGROUND)} className="font-semibold text-primary hover:underline">
            {t("STATUS.PLAYGROUND")}
          </Link>
        </>
      )}
    </div>
  );
};

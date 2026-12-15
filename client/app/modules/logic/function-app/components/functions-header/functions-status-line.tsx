import { Link } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES } from "@/modules/logic/function-app/constants/function-app.constant";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { useDeployerName } from "@/modules/logic/function-app/hooks/use-deployer-name";
import { useLastLiveDeploy } from "@/modules/logic/function-app/hooks/use-deploys";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { changeCount } from "@/modules/logic/function-app/utils/workspace";
import { formatRelativeTime } from "@/modules/logic/lib/format";

/** "● Live › · 2 h ago by Nadia R. · 3 changes not deployed", or "Nothing deployed yet". */
export const FunctionsStatusLine = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const { data: settings, isPending: settingsPending } = useFunctionAppSettings();
  const { data: workspace, isPending: workspacePending } = useWorkspace();
  const lastLive = useLastLiveDeploy();
  const who = useDeployerName(lastLive?.requestedBy, lastLive?.commitId);
  const changes = changeCount(workspace);
  const deployed = !!settings?.deployedCommitId;

  // Until both answers are in, a bone of the line's size: the text would jump ("Nothing deployed yet" -> "Live · 3 changes").
  if (settingsPending || workspacePending) {
    return (
      <span className="mt-1 flex h-4 items-center gap-3" aria-busy="true">
        <Skeleton className="h-3 w-40 motion-reduce:animate-none" />
        <Skeleton className="h-3 w-24 motion-reduce:animate-none" />
      </span>
    );
  }

  return (
    <span className="mt-1 flex flex-wrap items-center gap-x-3 gap-y-1 text-xs">
      {deployed ? (
        <Link to={scoped(FUNCTION_APP_ROUTES.DASHBOARD)} className="flex items-center gap-1.5 font-medium text-primary hover:underline">
          <span className="h-2 w-2 rounded-full bg-success shadow-[0_0_6px_hsl(var(--success))]" />
          <span>{t("WORKBENCH.HEADER_LIVE")}</span>
        </Link>
      ) : (
        <span className="flex items-center gap-1.5 text-medium-emphasis">
          <span className="h-2 w-2 rounded-full bg-muted-foreground" />
          <span>{t("STATUS.NOTHING_DEPLOYED")}</span>
        </span>
      )}
      {deployed && lastLive && (
        <span className="text-medium-emphasis">
          {who
            ? t("WORKBENCH.HEADER_AGO_BY", { ago: formatRelativeTime(lastLive.finishedAt ?? lastLive.requestedAt), name: who })
            : formatRelativeTime(lastLive.finishedAt ?? lastLive.requestedAt)}
        </span>
      )}
      {changes > 0 && <span className="font-medium text-warning-800">{t("WORKBENCH.HEADER_NOT_DEPLOYED", { count: changes })}</span>}
    </span>
  );
};

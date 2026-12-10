import { Link } from "react-router";
import { useQuery } from "@tanstack/react-query";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES } from "@/modules/logic/function-app/constants/function-app.constant";
import { appLogService } from "@/modules/logic/function-app/services/app-log.service";
import { functionBeService } from "@/modules/logic/function-app/services/function-be.service";
import type { IAppLogLine } from "@/modules/logic/function-app/types/app-log.types";
import { callOf, HOUR_MS, mergeLines, serviceLinesOf } from "@/modules/logic/function-app/utils/app-log";
import { formatTimeOfDay } from "@/modules/logic/functions/utils/format";

/** Lines the card shows. */
export const CARD_LINES = 50;
/** The card reads the history again this often (a read, not a stream: it must not use a stream slot). */
export const CARD_REFRESH_MS = 10_000;
export const APP_LOG_QUERY_KEY = ["function-app", "app-log-card"] as const;

/** The newest app lines plus the service's own events (pod events, deploys, pause) in the same range, oldest first. */
const readCardLines = async (): Promise<IAppLogLine[]> => {
  const [page, pods, audit] = await Promise.all([
    appLogService.getLogs({ limit: CARD_LINES }),
    functionBeService.getPodEvents(0, CARD_LINES).catch(() => null),
    functionBeService.getAudit(0, CARD_LINES).catch(() => null),
  ]);
  const oldestFirst = [...page.lines].reverse();
  const since = oldestFirst[0]?.at ?? new Date(Date.now() - HOUR_MS).toISOString();
  return mergeLines(oldestFirst, serviceLinesOf(pods?.items ?? [], audit?.items ?? [], since), CARD_LINES);
};

/** Dashboard card: the newest lines of the app log (all functions), with a link to the LOGS panel. */
export const LiveLogsCard = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const { data, isLoading, isError } = useQuery({
    queryKey: APP_LOG_QUERY_KEY,
    queryFn: readCardLines,
    refetchInterval: CARD_REFRESH_MS,
    retry: false,
  });
  const lines = data ?? [];

  const body = () => {
    if (isLoading) return <p className="text-sm text-low-emphasis">{t("APP_LOG.LOADING")}</p>;
    if (isError) return <p className="text-sm text-low-emphasis">{t("APP_LOG.LOAD_FAILED")}</p>;
    if (lines.length === 0) return <p className="text-sm text-low-emphasis">{t("APP_LOG.EMPTY")}</p>;
    return (
      <ul className="max-h-72 overflow-auto font-mono text-xs" aria-label={t("APP_LOG.CARD_TITLE")}>
        {lines.map((line) => {
          const call = callOf(line);
          return (
          <li key={line.id} className={`flex flex-wrap gap-x-2${line.muted ? " opacity-60" : ""}`} data-level={line.level} data-kind={line.kind}>
            <span className="text-low-emphasis">{formatTimeOfDay(line.at)}</span>
            <span className={line.level === "error" ? "text-error" : "text-medium-emphasis"}>{line.functionId || t("APP_LOG.APP")}</span>
            <span className="min-w-0 break-words">{call ? `${call.method} ${call.path} ${call.status}` : line.message}</span>
          </li>
          );
        })}
      </ul>
    );
  };

  return (
    <Card>
      <CardContent className="flex flex-col gap-2 p-5">
        <div className="flex items-center justify-between gap-2">
          <h2 className="text-base font-semibold">{t("APP_LOG.CARD_TITLE")}</h2>
          <Link className="text-sm text-primary underline" to={`${scoped(FUNCTION_APP_ROUTES.LIST)}?panel=logs`}>
            {t("APP_LOG.OPEN_LOGS")}
          </Link>
        </div>
        <p className="text-xs text-low-emphasis">{t("APP_LOG.CARD_NOTE")}</p>
        {body()}
      </CardContent>
    </Card>
  );
};

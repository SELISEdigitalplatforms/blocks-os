import { Link } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES } from "@/modules/logic/function-app/constants/function-app.constant";
import { RunOutcome } from "@/modules/logic/function-app/pages/dashboard-page/dashboard-parts";
import { TitleWithHelp } from "@/modules/logic/function-app/pages/dashboard-page/help-tip";
import type { IFunctionRun } from "@/modules/logic/function-app/types/function-app.types";
import type { ITimelineEvent } from "@/modules/logic/function-app/utils/dashboard";
import { formatTimeOfDay } from "@/modules/logic/lib/format";

const eventTone = (event: { warn: boolean; muted?: boolean }): string => {
  if (event.muted) return "text-low-emphasis";
  return event.warn ? "text-warning-800" : "";
};

/** Pod and audit events, newest first; the failed-events alert opens the Events tab. */
export const EventsCard = ({ events, failedEventsPath }: Readonly<{ events: ITimelineEvent[]; failedEventsPath: string }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <Card>
      <CardContent className="flex flex-col gap-2 p-5">
        <TitleWithHelp title={t("DASHBOARD.EVENTS")} help={t("DASHBOARD.HELP_EVENTS")} />
        {events.length === 0 && <p className="text-xs text-medium-emphasis">{t("DASHBOARD.NO_EVENTS")}</p>}
        <ul className="flex flex-col gap-1.5 text-sm">
          {events.map((event) => (
            <li key={event.id} className="flex gap-3">
              <span className="shrink-0 font-mono text-xs text-low-emphasis">{formatTimeOfDay(event.at).slice(0, 5)}</span>
              {event.failedEvents ? (
                <Link to={failedEventsPath} className={cn(eventTone(event), "hover:underline")}>
                  {event.text}
                </Link>
              ) : (
                <span className={eventTone(event)}>{event.text}</span>
              )}
            </li>
          ))}
        </ul>
      </CardContent>
    </Card>
  );
};

/** The latest runs of all functions; a run opens in the Functions page. */
export const RecentRunsCard = ({ runs }: Readonly<{ runs: Omit<IFunctionRun, "logs">[] }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  return (
    <Card>
      <CardContent className="flex flex-col gap-2 p-5">
        <TitleWithHelp title={t("DASHBOARD.RECENT_RUNS")} help={t("DASHBOARD.HELP_RECENT_RUNS")} />
        {runs.length === 0 && <p className="text-xs text-medium-emphasis">{t("DASHBOARD.NO_RUNS")}</p>}
        <ul className="flex flex-col gap-1.5 text-sm">
          {runs.map((run) => (
            <li key={run.requestId} className="flex items-center gap-3">
              <span className="shrink-0 font-mono text-xs text-low-emphasis">{formatTimeOfDay(run.at).slice(0, 8)}</span>
              <Link
                to={`${scoped(FUNCTION_APP_ROUTES.LIST)}?runId=${encodeURIComponent(run.requestId)}`}
                className="min-w-0 flex-1 truncate font-mono text-xs hover:text-primary hover:underline"
              >
                {run.functionId || run.requestId}
              </Link>
              <RunOutcome run={run} />
            </li>
          ))}
        </ul>
      </CardContent>
    </Card>
  );
};

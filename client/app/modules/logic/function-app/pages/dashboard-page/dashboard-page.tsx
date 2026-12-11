import { useState } from "react";
import { Link, useSearchParams } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { Loader2, Pause, Play } from "lucide-react";
import { PageHeader } from "@/components/page-header/page-header";
import PageBreadcrumb from "@/components/breadcrumb/breadcrumb";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui-kits/table/table";
import { showErrorToast } from "@/hooks/use-toast";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_CRUMBS, FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES } from "@/modules/logic/function-app/constants/function-app.constant";
import { LoadError } from "@/modules/logic/function-app/components/os-pages/load-error";
import { LiveLogsCard } from "@/modules/logic/function-app/pages/dashboard-page/live-logs-card";
import { DeploysCard } from "@/modules/logic/function-app/pages/dashboard-page/deploys-card";
import { PauseNotice } from "@/modules/logic/function-app/pages/dashboard-page/pause-notice";
import { ProjectSwitchesCard } from "@/modules/logic/function-app/pages/dashboard-page/project-switches-card";
import { PodCharts, TrafficCharts } from "@/modules/logic/function-app/pages/dashboard-page/dashboard-charts";
import { PodDetailSheet } from "@/modules/logic/function-app/pages/dashboard-page/pod-detail-sheet";
import { RANGE_KEYS, RangePicker } from "@/modules/logic/function-app/pages/dashboard-page/range-picker";
import { UptimeCard } from "@/modules/logic/function-app/pages/dashboard-page/uptime-card";
import { StorageBanner } from "@/modules/logic/function-app/components/limits/storage-notice";
import { DailySummaryCard } from "@/modules/logic/function-app/pages/dashboard-page/daily-summary-card";
import { FailedEventsNote, useFailedEventsPath } from "@/modules/logic/function-app/pages/dashboard-page/failed-events-note";
import { DASH, PodsCard, RunOutcome, StatGrid } from "@/modules/logic/function-app/pages/dashboard-page/dashboard-parts";
import { usePauseResume, useTenantStatus } from "@/modules/logic/function-app/hooks/use-deploys";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { useLive } from "@/modules/logic/function-app/hooks/use-live";
import { useAudit, useFunctionStats, usePodEvents, usePodStats, useRuns, useStats, useUptime } from "@/modules/logic/function-app/hooks/use-monitor";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import type { ITenantPause, TenantState } from "@/modules/logic/function-app/types/function-app.types";
import { functionLoad, parseRange, podUsage, refreshMsFor, timeline, type RangeId } from "@/modules/logic/function-app/utils/dashboard";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { functionIds } from "@/modules/logic/function-app/utils/workspace";
import { formatTimeOfDay } from "@/modules/logic/lib/format";
import { rememberInstances } from "@/modules/logic/function-app/utils/instance-label";

const WINDOW_MINUTES = 30;
const REFRESH_MS = 30_000;

const StateBanner = ({ state, pause }: Readonly<{ state: TenantState | undefined; pause: ITenantPause | undefined }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (state === "sleeping") {
    return <p className="rounded-md border border-blue-200 bg-blue-50 px-4 py-3 text-sm text-blue-800">{t("DASHBOARD.SLEEPING_BANNER")}</p>;
  }
  if (state !== "paused") return null;
  return (
    <div className="rounded-md border border-warning-200 bg-warning-50 px-4 py-3 text-sm text-warning-800">
      <PauseNotice pause={pause} />
    </div>
  );
};

/** Pause while the functions run, Resume while paused; nothing in the other states. */
const PauseResumeButton = ({ state, isPending, onToggle }: Readonly<{ state: TenantState | undefined; isPending: boolean; onToggle: (pause: boolean) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (state !== "running" && state !== "paused") return null;
  const pause = state === "running";
  let icon = <Play className="h-3.5 w-3.5" />;
  if (isPending) icon = <Loader2 className="h-3.5 w-3.5 animate-spin" />;
  else if (pause) icon = <Pause className="h-3.5 w-3.5" />;
  return (
    <Button variant="outline" className="gap-1.5" onClick={() => onToggle(pause)} disabled={isPending}>
      {icon}
      <span>{pause ? t("DASHBOARD.PAUSE") : t("DASHBOARD.RESUME")}</span>
    </Button>
  );
};

const eventTone = (event: { warn: boolean; muted?: boolean }): string => {
  if (event.muted) return "text-low-emphasis";
  return event.warn ? "text-warning-800" : "";
};

/** How the deployed functions are doing right now: state, pods, traffic, per function, events, recent runs. */
export const DashboardPage = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const { live, mode, failed } = useLive();
  rememberInstances(live?.pods ?? []);
  const statusQuery = useTenantStatus({ refetchInterval: REFRESH_MS });
  const status = statusQuery.data;
  const { data: settings } = useFunctionAppSettings();
  const { data: workspace } = useWorkspace();
  const [params, setParams] = useSearchParams();
  const range = parseRange(params.get("range"));
  const rangeRefresh = refreshMsFor(range.minutes);
  const stats = useStats(range.minutes, null, { refetchInterval: rangeRefresh });
  const podStats = usePodStats(range.minutes, { refetchInterval: rangeRefresh });
  const uptime = useUptime(range.minutes, { refetchInterval: rangeRefresh });
  const [selectedPod, setSelectedPod] = useState<string | null>(null);
  const ids = functionIds(workspace);
  const perFunction = useFunctionStats(ids, WINDOW_MINUTES, { refetchInterval: REFRESH_MS });
  const podEvents = usePodEvents(8, { refetchInterval: REFRESH_MS });
  const audit = useAudit(8, { refetchInterval: REFRESH_MS });
  const runs = useRuns({}, 8, { autoRefresh: true });
  const pauseResume = usePauseResume();
  const state = live?.state ?? status?.state;
  const usage = podUsage(live, status?.plan);
  const stopped = state === "paused" || state === "sleeping";
  const planKey = status?.plan?.plan === "free" ? "DASHBOARD.PLAN_FREE" : "DASHBOARD.PLAN_SUBSCRIBED";
  const planLabel = status?.plan ? t(planKey) : "";
  const events = timeline(podEvents.data?.items ?? [], audit.data?.items ?? []);
  const failedEventsPath = useFailedEventsPath();

  const changeRange = (id: RangeId) =>
    setParams(
      (previous) => {
        const next = new URLSearchParams(previous);
        if (id === "1h") next.delete("range");
        else next.set("range", id);
        return next;
      },
      { replace: true },
    );

  const toggle = async (pause: boolean) => {
    try {
      await pauseResume.mutateAsync(pause);
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("DASHBOARD.TOGGLE_FAILED") });
    }
  };

  const updates = () => {
    if (stopped) return t("DASHBOARD.UPDATES_PAUSED");
    if (mode === "streaming") return t("DASHBOARD.UPDATES_LIVE");
    return failed ? t("DASHBOARD.UPDATES_FAILED") : t("DASHBOARD.UPDATES_POLLING");
  };

  if (statusQuery.isError && !status && !live) {
    return (
      <div className="flex flex-col px-6 py-4">
        <LoadError title={t("OS_PAGES.DASHBOARD_ERROR_TITLE")} onRetry={() => statusQuery.refetch()} />
      </div>
    );
  }

  return (
    <div className="flex flex-col">
      <div className="px-6 pb-2 pt-4">
        <PageBreadcrumb breadcrumbIndex={3} customTitles={FUNCTION_APP_CRUMBS} />
      </div>
      <section className="flex flex-col gap-5 px-6 pb-8">
        <PageHeader
          className="mb-0 sm:mb-0"
          title={t("DASHBOARD.TITLE")}
          description={
            <>
              <span className="block">{t("DASHBOARD.SUBTITLE")}</span>
              <span className={cn("mt-1 block text-xs", failed ? "text-error" : "text-medium-emphasis")}>{updates()}</span>
            </>
          }
          actions={
            <div className="flex flex-wrap items-center justify-end gap-2">
              <RangePicker value={range.id} onChange={changeRange} />
              <PauseResumeButton state={state} isPending={pauseResume.isPending} onToggle={toggle} />
              <Button variant="outline" asChild>
                <Link to={scoped(FUNCTION_APP_ROUTES.LIST)}>{t("DETAIL.BACK")}</Link>
              </Button>
            </div>
          }
        />

        <StateBanner state={state} pause={live?.pause ?? status?.pause} />

        <StorageBanner />

        <FailedEventsNote />

        <StatGrid state={state} live={live} usage={usage} deployedCommit={settings?.deployedCommitId} planLabel={planLabel} blocksApi={status?.blocksApi} />

        <UptimeCard
          uptime={uptime.data}
          isLoading={uptime.isLoading}
          isError={uptime.isError}
          onRetry={() => uptime.refetch()}
          rangeLabel={t(RANGE_KEYS[range.id])}
        />

        <div className="grid items-start gap-4 lg:grid-cols-2">
          <PodCharts
            stats={podStats.data}
            state={{ isLoading: podStats.isLoading, isError: podStats.isError, onRetry: () => podStats.refetch() }}
            rangeMinutes={range.minutes}
          />
          <TrafficCharts
            points={stats.data ?? []}
            state={{ isLoading: stats.isLoading, isError: stats.isError, onRetry: () => stats.refetch() }}
            rangeMinutes={range.minutes}
            now={stats.dataUpdatedAt}
          />
        </div>

        <DailySummaryCard functionIds={ids} />

        <LiveLogsCard />

        <PodsCard pods={live?.pods ?? []} onSelect={setSelectedPod} />
        <PodDetailSheet name={selectedPod} onClose={() => setSelectedPod(null)} />

        <div className="grid items-start gap-4 xl:grid-cols-2">
          <ProjectSwitchesCard />
          <DeploysCard />
        </div>

        <div className="grid items-start gap-4 xl:grid-cols-2">
          <Card>
            <CardContent className="flex flex-col gap-3 p-5">
              <span className="text-base font-semibold">{t("DASHBOARD.PER_FUNCTION")}</span>
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>{t("TABLE.FUNCTION")}</TableHead>
                    <TableHead>{t("DASHBOARD.PER_MIN")}</TableHead>
                    <TableHead>{t("DASHBOARD.P95")}</TableHead>
                    <TableHead>{t("DASHBOARD.ERRORS")}</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {perFunction.map((query, index) => {
                    const load = functionLoad(query.data ?? [], WINDOW_MINUTES);
                    const id = ids[index];
                    return (
                      <TableRow key={id}>
                        <TableCell>
                          <Link to={scoped(FUNCTION_APP_ROUTES.DETAIL(id))} className="font-mono text-sm hover:text-primary hover:underline">
                            {id}
                          </Link>
                        </TableCell>
                        <TableCell className="text-sm">{load.perMinute}</TableCell>
                        <TableCell className="text-sm">{load.p95Ms === null ? DASH : `${load.p95Ms} ms`}</TableCell>
                        <TableCell className="text-sm">{load.errorPercent === null ? DASH : `${load.errorPercent}%`}</TableCell>
                      </TableRow>
                    );
                  })}
                </TableBody>
              </Table>
            </CardContent>
          </Card>
          <div className="flex flex-col gap-4">
            <Card>
              <CardContent className="flex flex-col gap-2 p-5">
                <span className="text-base font-semibold">{t("DASHBOARD.EVENTS")}</span>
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
            <Card>
              <CardContent className="flex flex-col gap-2 p-5">
                <span className="text-base font-semibold">{t("DASHBOARD.RECENT_RUNS")}</span>
                {(runs.data?.runs ?? []).length === 0 && <p className="text-xs text-medium-emphasis">{t("DASHBOARD.NO_RUNS")}</p>}
                <ul className="flex flex-col gap-1.5 text-sm">
                  {(runs.data?.runs ?? []).map((run) => (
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
          </div>
        </div>
      </section>
    </div>
  );
};

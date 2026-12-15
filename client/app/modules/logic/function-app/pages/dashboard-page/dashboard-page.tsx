import { useState } from "react";
import { Link, useSearchParams } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { useIsFetching, useQueryClient } from "@tanstack/react-query";
import { Loader2, Pause, Play } from "lucide-react";
import { PageHeader } from "@/components/page-header/page-header";
import PageBreadcrumb from "@/components/breadcrumb/breadcrumb";
import { Button } from "@/components/ui-kits/button/button";
import { showErrorToast } from "@/hooks/use-toast";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_CRUMBS, FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES } from "@/modules/logic/function-app/constants/function-app.constant";
import { LoadError } from "@/modules/logic/function-app/components/os-pages/load-error";
import { LimitsLink } from "@/modules/logic/function-app/components/limits/limits-link";
import { LiveLogsCard } from "@/modules/logic/function-app/pages/dashboard-page/live-logs-card";
import { DeploysCard } from "@/modules/logic/function-app/pages/dashboard-page/deploys-card";
import { PauseNotice } from "@/modules/logic/function-app/pages/dashboard-page/pause-notice";
import { ProjectSwitchesCard } from "@/modules/logic/function-app/pages/dashboard-page/project-switches-card";
import { PodCharts, TrafficCharts } from "@/modules/logic/function-app/pages/dashboard-page/dashboard-charts";
import { DailyTrendChart } from "@/modules/logic/function-app/pages/dashboard-page/daily-trend-chart";
import { PodDetailSheet } from "@/modules/logic/function-app/pages/dashboard-page/pod-detail-sheet";
import { RANGE_KEYS, RangePicker } from "@/modules/logic/function-app/pages/dashboard-page/range-picker";
import { RangeKpis } from "@/modules/logic/function-app/pages/dashboard-page/range-kpis";
import { RefreshStatus } from "@/modules/logic/function-app/pages/dashboard-page/refresh-status";
import { FunctionBreakdownCard } from "@/modules/logic/function-app/pages/dashboard-page/function-breakdown-card";
import { FunctionDrillSheet } from "@/modules/logic/function-app/pages/dashboard-page/function-drill-sheet";
import { EventsCard, RecentRunsCard } from "@/modules/logic/function-app/pages/dashboard-page/activity-cards";
import { TitleWithHelp } from "@/modules/logic/function-app/pages/dashboard-page/help-tip";
import { UptimeCard } from "@/modules/logic/function-app/pages/dashboard-page/uptime-card";
import { StorageBanner } from "@/modules/logic/function-app/components/limits/storage-notice";
import { DailySummaryCard } from "@/modules/logic/function-app/pages/dashboard-page/daily-summary-card";
import { FailedEventsNote, useFailedEventsPath } from "@/modules/logic/function-app/pages/dashboard-page/failed-events-note";
import { PodsCard, StatGrid } from "@/modules/logic/function-app/pages/dashboard-page/dashboard-parts";
import { usePauseResume, useTenantStatus } from "@/modules/logic/function-app/hooks/use-deploys";
import { useFailedEventCount } from "@/modules/logic/function-app/hooks/use-events";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { useLive } from "@/modules/logic/function-app/hooks/use-live";
import { MONITOR_KEY, useAudit, usePodEvents, usePodStats, useRangeSummary, useRuns, useStats, useUptime } from "@/modules/logic/function-app/hooks/use-monitor";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import type { ITenantPause, TenantState } from "@/modules/logic/function-app/types/function-app.types";
import { detailMinutes, parseRange, podUsage, refreshMsFor, timeline, type RangeId } from "@/modules/logic/function-app/utils/dashboard";
import { dayRows, rangeStats } from "@/modules/logic/function-app/utils/range-stats";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { functionIds } from "@/modules/logic/function-app/utils/workspace";
import { rememberInstances } from "@/modules/logic/function-app/utils/instance-label";

const REFRESH_MS = 30_000;
const FAILED_EVENTS_REFRESH_MS = 60_000;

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

/** Newest time (ms) any of the given answers came in; null before the first. */
const newest = (...times: (number | null | undefined)[]) => {
  const known = times.filter((time): time is number => typeof time === "number" && time > 0);
  return known.length > 0 ? Math.max(...known) : null;
};

/** How the deployed functions are doing: live numbers, the chosen range's numbers and trends, per function, events, runs. */
export const DashboardPage = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const queryClient = useQueryClient();
  const { live, mode, failed, updatedAt: liveUpdatedAt } = useLive();
  rememberInstances(live?.pods ?? []);
  const statusQuery = useTenantStatus({ refetchInterval: REFRESH_MS });
  const status = statusQuery.data;
  const { data: settings } = useFunctionAppSettings();
  const { data: workspace } = useWorkspace();
  const [params, setParams] = useSearchParams();
  const range = parseRange(params.get("range"));
  const rangeRefresh = refreshMsFor(range.minutes);
  const detail = detailMinutes(range.minutes);
  const longRange = detail < range.minutes;
  const stats = useStats(range.minutes, null, { refetchInterval: rangeRefresh });
  const summary = useRangeSummary(range.minutes, { refetchInterval: rangeRefresh });
  const podStats = usePodStats(detail, { refetchInterval: rangeRefresh });
  const uptime = useUptime(detail, { refetchInterval: rangeRefresh });
  const [selectedPod, setSelectedPod] = useState<string | null>(null);
  const [selectedFunction, setSelectedFunction] = useState<string | null>(null);
  const ids = functionIds(workspace);
  const podEvents = usePodEvents(8, { refetchInterval: REFRESH_MS });
  const audit = useAudit(8, { refetchInterval: REFRESH_MS });
  const runs = useRuns({}, 8, { autoRefresh: true });
  const failedEvents = useFailedEventCount({ refetchInterval: FAILED_EVENTS_REFRESH_MS });
  const fetching = useIsFetching({ queryKey: MONITOR_KEY });
  const pauseResume = usePauseResume();
  const state = live?.state ?? status?.state;
  const usage = podUsage(live, status?.plan);
  const stopped = state === "paused" || state === "sleeping";
  const planKey = status?.plan?.plan === "free" ? "DASHBOARD.PLAN_FREE" : "DASHBOARD.PLAN_SUBSCRIBED";
  const planLabel = status?.plan ? t(planKey) : "";
  const events = timeline(podEvents.data?.items ?? [], audit.data?.items ?? []);
  const failedEventsPath = useFailedEventsPath();
  const rangeLabel = t(RANGE_KEYS[range.id]);
  const numbers = summary.data ? rangeStats(summary.data.summary, summary.data.daily, ids) : undefined;
  const summaryState = { isLoading: summary.isLoading, isError: summary.isError, onRetry: () => summary.refetch() };
  const statsState = { isLoading: stats.isLoading || summary.isLoading, isError: stats.isError || summary.isError, onRetry: () => queryClient.invalidateQueries({ queryKey: MONITOR_KEY }) };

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

  const refresh = () => {
    queryClient.invalidateQueries({ queryKey: MONITOR_KEY }).catch(() => undefined);
    statusQuery.refetch().catch(() => undefined);
  };

  const toggle = async (pause: boolean) => {
    try {
      await pauseResume.mutateAsync(pause);
      // State, uptime and the instance charts change at once: read them again instead of waiting for the next refresh.
      await queryClient.invalidateQueries({ queryKey: MONITOR_KEY });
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
              <RefreshStatus updatedAt={newest(liveUpdatedAt, summary.dataUpdatedAt, stats.dataUpdatedAt, statusQuery.dataUpdatedAt)} refreshing={fetching > 0} onRefresh={refresh} />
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

        <div className="flex flex-col gap-2">
          <TitleWithHelp className="flex items-center gap-1.5 text-sm font-semibold" title={t("DASHBOARD.SECTION_NOW")} help={t("DASHBOARD.HELP_SECTION_NOW")} />
          <StatGrid state={state} live={live} usage={usage} deployedCommit={settings?.deployedCommitId} planLabel={planLabel} blocksApi={status?.blocksApi} />
        </div>

        <div className="flex flex-col gap-2">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <TitleWithHelp className="flex items-center gap-1.5 text-sm font-semibold" title={t("DASHBOARD.SECTION_RANGE", { range: rangeLabel })} help={t("DASHBOARD.HELP_SECTION_RANGE")} />
            <div className="flex flex-wrap items-center gap-3">
              <span className="text-xs text-medium-emphasis">
                <LimitsLink />
              </span>
              <RangePicker value={range.id} onChange={changeRange} />
            </div>
          </div>
          <RangeKpis stats={numbers} state={summaryState} rangeMinutes={range.minutes} backlog={live?.backlog} failedEvents={failedEvents} eventsPath={failedEventsPath} />
          {longRange && <p className="text-xs text-medium-emphasis">{t("DASHBOARD.LONG_RANGE_NOTE")}</p>}
        </div>

        <div className="grid items-start gap-4 lg:grid-cols-2">
          {longRange ? (
            <DailyTrendChart rows={dayRows(summary.data?.daily ?? [], stats.data ?? [], range.minutes, Math.max(stats.dataUpdatedAt, summary.dataUpdatedAt))} state={statsState} />
          ) : (
            <TrafficCharts
              points={stats.data ?? []}
              state={{ isLoading: stats.isLoading, isError: stats.isError, onRetry: () => stats.refetch() }}
              rangeMinutes={range.minutes}
              now={stats.dataUpdatedAt}
            />
          )}
          <PodCharts
            stats={podStats.data}
            state={{ isLoading: podStats.isLoading, isError: podStats.isError, onRetry: () => podStats.refetch() }}
            rangeMinutes={detail}
          />
        </div>

        <FunctionBreakdownCard stats={numbers} partial={summary.data?.partial ?? false} state={summaryState} rangeLabel={rangeLabel} onOpen={setSelectedFunction} />
        <FunctionDrillSheet
          functionId={selectedFunction}
          row={numbers?.functions.find((row) => row.functionId === selectedFunction)}
          rangeMinutes={range.minutes}
          rangeLabel={rangeLabel}
          eventsPath={failedEventsPath}
          onClose={() => setSelectedFunction(null)}
        />

        <UptimeCard
          uptime={uptime.data}
          isLoading={uptime.isLoading}
          isError={uptime.isError}
          onRetry={() => uptime.refetch()}
          rangeLabel={t(RANGE_KEYS[longRange ? "7d" : range.id])}
        />

        <PodsCard pods={live?.pods ?? []} onSelect={setSelectedPod} />
        <PodDetailSheet name={selectedPod} onClose={() => setSelectedPod(null)} />

        <div className="grid items-start gap-4 xl:grid-cols-2">
          <EventsCard events={events} failedEventsPath={failedEventsPath} />
          <RecentRunsCard runs={runs.data?.runs ?? []} />
        </div>

        <DailySummaryCard functionIds={ids} />

        <LiveLogsCard />

        <div className="grid items-start gap-4 xl:grid-cols-2">
          <ProjectSwitchesCard />
          <DeploysCard />
        </div>
      </section>
    </div>
  );
};

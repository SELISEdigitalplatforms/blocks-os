import { Link } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { Loader2, Pause, Play } from "lucide-react";
import PageBreadcrumb from "@/components/breadcrumb/breadcrumb";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui-kits/table/table";
import { showErrorToast } from "@/hooks/use-toast";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_CRUMBS, FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { EnvBadge } from "@/modules/logic/function-app/components/app-status-line/app-status-line";
import { RunOutcome } from "@/modules/logic/function-app/components/detail/runs-tab";
import { RequestsChart, StatCard } from "@/modules/logic/function-app/pages/dashboard-page/dashboard-parts";
import { usePauseResume, useTenantStatus } from "@/modules/logic/function-app/hooks/use-deploys";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { useLive } from "@/modules/logic/function-app/hooks/use-live";
import { useAudit, useFunctionStats, usePodEvents, useRuns, useStats } from "@/modules/logic/function-app/hooks/use-monitor";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import type { TenantState } from "@/modules/logic/function-app/types/function-app.types";
import { functionLoad, podUsage, timeline } from "@/modules/logic/function-app/utils/dashboard";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { functionIds } from "@/modules/logic/function-app/utils/workspace";
import { formatRelativeTime, formatTimeOfDay } from "@/modules/logic/functions/utils/format";

const WINDOW_MINUTES = 30;
const REFRESH_MS = 30_000;
const DASH = "—";

const STATE_KEYS: Record<TenantState, string> = {
  running: "DASHBOARD.STATE_RUNNING",
  sleeping: "DASHBOARD.STATE_SLEEPING",
  starting: "DASHBOARD.STATE_STARTING",
  paused: "DASHBOARD.STATE_PAUSED",
  failed: "DASHBOARD.STATE_FAILED",
  none: "DASHBOARD.STATE_NONE",
};

const StateBanner = ({ state, onResume, isPending }: { state: TenantState | undefined; onResume: () => void; isPending: boolean }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (state === "sleeping") {
    return <p className="rounded-md border border-blue-200 bg-blue-50 px-4 py-3 text-sm text-blue-800">{t("DASHBOARD.SLEEPING_BANNER")}</p>;
  }
  if (state !== "paused") return null;
  return (
    <div className="flex flex-wrap items-center gap-3 rounded-md border border-warning-200 bg-warning-50 px-4 py-3 text-sm text-warning-800">
      <p className="min-w-0 flex-1">{t("DASHBOARD.PAUSED_BANNER")}</p>
      <Button size="sm" className="gap-1.5" onClick={onResume} disabled={isPending}>
        <Play className="h-3.5 w-3.5" />
        {t("DASHBOARD.RESUME")}
      </Button>
    </div>
  );
};

/** How the deployed functions are doing right now: state, pods, traffic, per function, events, recent runs. */
export const DashboardPage = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const { live, mode, failed } = useLive();
  const { data: status } = useTenantStatus({ refetchInterval: REFRESH_MS });
  const { data: settings } = useFunctionAppSettings();
  const { data: workspace } = useWorkspace();
  const stats = useStats(WINDOW_MINUTES, null, { refetchInterval: REFRESH_MS });
  const ids = functionIds(workspace);
  const perFunction = useFunctionStats(ids, WINDOW_MINUTES, { refetchInterval: REFRESH_MS });
  const podEvents = usePodEvents(8, { refetchInterval: REFRESH_MS });
  const audit = useAudit(8, { refetchInterval: REFRESH_MS });
  const runs = useRuns(null, 0, 8, { autoRefresh: true });
  const pauseResume = usePauseResume();
  const state = live?.state ?? status?.state;
  const usage = podUsage(live, status?.plan);
  const traffic = live?.traffic ?? null;
  const stopped = state === "paused" || state === "sleeping";
  const planKey = status?.plan?.plan === "free" ? "DASHBOARD.PLAN_FREE" : "DASHBOARD.PLAN_SUBSCRIBED";
  const planLabel = status?.plan ? t(planKey) : "";
  const events = timeline(podEvents.data?.items ?? [], audit.data?.items ?? []);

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

  return (
    <div className="flex flex-col">
      <div className="px-6 pb-2 pt-4">
        <PageBreadcrumb breadcrumbIndex={3} customTitles={FUNCTION_APP_CRUMBS} />
      </div>
      <section className="flex flex-col gap-5 px-6 pb-8">
        <div className="flex flex-wrap items-start justify-between gap-4">
          <div>
            <h1 className="text-2xl font-bold tracking-tight">{t("DASHBOARD.TITLE")}</h1>
            <p className="mt-1 flex items-center gap-1.5 text-sm text-medium-emphasis">
              <span>{t("DASHBOARD.SUBTITLE")}</span>
              <EnvBadge />
            </p>
            <p className={cn("mt-2 text-xs", failed ? "text-error" : "text-medium-emphasis")}>{updates()}</p>
          </div>
          <div className="flex gap-2">
            {state === "running" && (
              <Button size="sm" variant="outline" className="gap-1.5" onClick={() => toggle(true)} disabled={pauseResume.isPending}>
                {pauseResume.isPending ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Pause className="h-3.5 w-3.5" />}
                {t("DASHBOARD.PAUSE")}
              </Button>
            )}
            <Button size="sm" variant="outline" asChild>
              <Link to={scoped(FUNCTION_APP_ROUTES.LIST)}>{t("DETAIL.BACK")}</Link>
            </Button>
          </div>
        </div>

        <StateBanner state={state} onResume={() => toggle(false)} isPending={pauseResume.isPending} />

        <div className="grid grid-cols-2 gap-3 md:grid-cols-4">
          <StatCard
            label={t("DASHBOARD.STATE")}
            value={state ? t(STATE_KEYS[state]) : DASH}
            hint={[shortId(settings?.deployedCommitId), planLabel].filter(Boolean).join(" · ")}
          />
          <StatCard
            label={t("DASHBOARD.PODS")}
            value={stopped ? t("DASHBOARD.STOPPED") : t("DASHBOARD.PODS_READY", { ready: usage.ready, total: usage.total })}
            hint={usage.oldestStart ? t("DASHBOARD.UP", { ago: formatRelativeTime(usage.oldestStart), restarts: usage.restarts }) : undefined}
          />
          <StatCard label={t("DASHBOARD.CPU")} value={usage.cpuPercent === null ? DASH : `${usage.cpuPercent}%`} hint={t("DASHBOARD.OF_POD")} />
          <StatCard
            label={t("DASHBOARD.MEMORY")}
            value={usage.memoryUsedMi === null ? DASH : `${Math.round(usage.memoryUsedMi)} MB`}
            hint={usage.memoryLimitMi ? t("DASHBOARD.OF_MB", { limit: usage.memoryLimitMi }) : undefined}
          />
          <StatCard label={t("DASHBOARD.REQUESTS")} value={traffic ? `${traffic.requestsPerSecond}/s` : DASH} hint={t("DASHBOARD.LAST_MINUTE")} />
          <StatCard label={t("DASHBOARD.P95")} value={traffic ? `${traffic.p95Ms} ms` : DASH} hint={traffic ? t("DASHBOARD.P50", { ms: traffic.p50Ms }) : undefined} />
          <StatCard label={t("DASHBOARD.ERRORS")} value={traffic ? `${traffic.errorPercent}%` : DASH} hint={t("DASHBOARD.LAST_MINUTE")} />
          <StatCard label={t("DASHBOARD.WAITING")} value={live?.backlog ?? DASH} hint={t("DASHBOARD.WAITING_HINT")} />
        </div>

        <RequestsChart points={stats.data ?? []} />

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
                      <span className={event.warn ? "text-warning-800" : ""}>{event.text}</span>
                    </li>
                  ))}
                </ul>
              </CardContent>
            </Card>
            <Card>
              <CardContent className="flex flex-col gap-2 p-5">
                <span className="text-base font-semibold">{t("DASHBOARD.RECENT_RUNS")}</span>
                {(runs.data?.items ?? []).length === 0 && <p className="text-xs text-medium-emphasis">{t("DASHBOARD.NO_RUNS")}</p>}
                <ul className="flex flex-col gap-1.5 text-sm">
                  {(runs.data?.items ?? []).map((run) => (
                    <li key={`${run.requestId}-${run.podName}`} className="flex items-center gap-3">
                      <span className="shrink-0 font-mono text-xs text-low-emphasis">{formatTimeOfDay(run.endedAt).slice(0, 8)}</span>
                      <Link
                        to={`${scoped(FUNCTION_APP_ROUTES.DETAIL(run.functionId))}?tab=runs&runId=${encodeURIComponent(run.requestId)}`}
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

import { Link } from "react-router";
import { useT } from "@seliseblocks/genesis-os";
import { RotateCcw } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { formatUiNumber } from "@/lib/ui-locale";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { DASH, StatCard } from "@/modules/logic/function-app/pages/dashboard-page/dashboard-parts";
import type { IRangeStats } from "@/modules/logic/function-app/utils/range-stats";
import { formatDuration } from "@/modules/logic/lib/format";

export interface IRangeKpisProps {
  stats: IRangeStats | undefined;
  state: { isLoading: boolean; isError: boolean; onRetry: () => void };
  rangeMinutes: number;
  /** Background items waiting in the queue now (live view); null/undefined = unknown. */
  backlog: number | null | undefined;
  /** Background events that failed in the last 7 days. */
  failedEvents: number;
  eventsPath: string;
}

/** "12.5" for an average; whole numbers stay whole. */
const perMinute = (count: number, minutes: number) => {
  const value = count / Math.max(1, minutes);
  return formatUiNumber(value, { maximumFractionDigits: value < 10 ? 2 : 0 });
};

const percent = (value: number | null) => (value === null ? DASH : `${formatUiNumber(value, { maximumFractionDigits: 1 })}%`);

const RangeKpisLoading = () => (
  <div className="grid grid-cols-2 gap-3 md:grid-cols-3 xl:grid-cols-6" aria-busy="true">
    {["runs", "success", "errors", "p50", "p95", "queue"].map((id) => (
      <Skeleton key={id} className="h-24 w-full" />
    ))}
  </div>
);

/** The numbers of the chosen range: runs, success rate, failed runs, p50/p95 duration and the background queue. */
export const RangeKpis = ({ stats, state, rangeMinutes, backlog, failedEvents, eventsPath }: Readonly<IRangeKpisProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (state.isLoading) return <RangeKpisLoading />;
  if (state.isError || !stats) {
    return (
      <div className="flex flex-wrap items-center gap-2 rounded-md border px-4 py-3 text-sm text-medium-emphasis" role="alert">
        <span>{t("DASHBOARD.KPI_FAILED")}</span>
        <Button variant="outline" size="sm" className="gap-1.5" onClick={state.onRetry}>
          <RotateCcw className="h-3.5 w-3.5" />
          <span>{t("OS_PAGES.TRY_AGAIN")}</span>
        </Button>
      </div>
    );
  }
  const { total } = stats;
  const latencyHint = stats.percentilesLastDaysOnly ? t("DASHBOARD.LATENCY_LAST_7_DAYS") : undefined;
  const queueValue = backlog ?? DASH;
  return (
    <div className="grid grid-cols-2 gap-3 md:grid-cols-3 xl:grid-cols-6">
      <StatCard
        testId="kpi-runs"
        label={t("DASHBOARD.KPI_RUNS")}
        help={t("DASHBOARD.HELP_RUNS")}
        value={formatUiNumber(total.count)}
        hint={t("DASHBOARD.KPI_PER_MINUTE", { value: perMinute(total.count, rangeMinutes) })}
      />
      <StatCard
        testId="kpi-success"
        label={t("DASHBOARD.KPI_SUCCESS")}
        help={t("DASHBOARD.HELP_SUCCESS")}
        value={percent(total.successPercent)}
        hint={total.count > 0 ? t("DASHBOARD.KPI_OK_OF", { ok: formatUiNumber(total.count - total.errors), count: formatUiNumber(total.count) }) : t("DASHBOARD.KPI_NO_RUNS")}
      />
      <StatCard
        testId="kpi-errors"
        label={t("DASHBOARD.KPI_FAILED_RUNS")}
        help={t("DASHBOARD.HELP_FAILED_RUNS")}
        value={formatUiNumber(total.errors)}
        hint={total.count > 0 ? t("DASHBOARD.KPI_OF_RUNS", { value: percent(total.successPercent === null ? null : 100 - total.successPercent) }) : undefined}
      />
      <StatCard
        testId="kpi-p50"
        label={t("DASHBOARD.KPI_P50")}
        help={t("DASHBOARD.HELP_P50")}
        value={total.p50Ms === null ? DASH : formatDuration(total.p50Ms)}
        hint={latencyHint ?? (total.avgMs === null ? undefined : t("DASHBOARD.KPI_AVERAGE", { value: formatDuration(total.avgMs) }))}
      />
      <StatCard testId="kpi-p95" label={t("DASHBOARD.KPI_P95")} help={t("DASHBOARD.HELP_P95")} value={total.p95Ms === null ? DASH : formatDuration(total.p95Ms)} hint={latencyHint} />
      <StatCard
        testId="kpi-queue"
        label={t("DASHBOARD.KPI_QUEUE")}
        help={t("DASHBOARD.HELP_QUEUE")}
        value={queueValue}
        hint={
          failedEvents > 0 ? (
            <Link to={eventsPath} className="text-warning-800 underline">
              {t("DASHBOARD.KPI_QUEUE_FAILED", { count: failedEvents })}
            </Link>
          ) : (
            t("DASHBOARD.KPI_QUEUE_NONE_FAILED")
          )
        }
      />
    </div>
  );
};

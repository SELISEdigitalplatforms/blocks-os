import { Link } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { Button } from "@/components/ui-kits/button/button";
import { Sheet, SheetContent, SheetDescription, SheetHeader, SheetTitle } from "@/components/ui-kits/sheet/sheet";
import { formatUiNumber } from "@/lib/ui-locale";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES } from "@/modules/logic/function-app/constants/function-app.constant";
import { useRuns, useStats } from "@/modules/logic/function-app/hooks/use-monitor";
import { ChartPanel, TimeLines, type ISeries } from "@/modules/logic/function-app/pages/dashboard-page/dashboard-charts";
import { DASH, RunOutcome } from "@/modules/logic/function-app/pages/dashboard-page/dashboard-parts";
import { detailMinutes, stepMinutesFor, trafficRows } from "@/modules/logic/function-app/utils/dashboard";
import type { IRangeFunction } from "@/modules/logic/function-app/utils/range-stats";
import { formatDuration, formatRelativeTime } from "@/modules/logic/lib/format";

/** Latest runs listed in the sheet. */
const LATEST_RUNS = 10;

const Fact = ({ label, value }: Readonly<{ label: string; value: string }>) => (
  <div className="flex min-w-0 flex-col gap-0.5">
    <span className="text-xs text-medium-emphasis">{label}</span>
    <span className="text-sm font-semibold">{value}</span>
  </div>
);

const Facts = ({ row }: Readonly<{ row: IRangeFunction | undefined }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const success = row?.successPercent ?? null;
  return (
    <div className="grid grid-cols-2 gap-3 sm:grid-cols-4">
      <Fact label={t("DASHBOARD.KPI_RUNS")} value={row ? formatUiNumber(row.count) : DASH} />
      <Fact label={t("DASHBOARD.KPI_SUCCESS")} value={success === null ? DASH : `${formatUiNumber(success, { maximumFractionDigits: 1 })}%`} />
      <Fact label={t("DASHBOARD.KPI_P50")} value={row?.p50Ms == null ? DASH : formatDuration(row.p50Ms)} />
      <Fact label={t("DASHBOARD.KPI_P95")} value={row?.p95Ms == null ? DASH : formatDuration(row.p95Ms)} />
    </div>
  );
};

const LatestRuns = ({ functionId }: Readonly<{ functionId: string }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const runs = useRuns({ functionId }, LATEST_RUNS);
  const items = runs.data?.runs ?? [];
  let body = (
    <ul className="flex flex-col gap-1.5 text-sm">
      {items.map((run) => (
        <li key={run.requestId} className="flex items-center gap-3">
          <Link
            to={`${scoped(FUNCTION_APP_ROUTES.LIST)}?runId=${encodeURIComponent(run.requestId)}`}
            className="min-w-0 flex-1 truncate text-xs hover:text-primary hover:underline"
            title={t("DASHBOARD.FN_OPEN_RUN")}
          >
            {[formatRelativeTime(run.at), run.trigger, formatDuration(run.durationMs), run.errorCode].filter(Boolean).join(" · ")}
          </Link>
          <RunOutcome run={run} />
        </li>
      ))}
    </ul>
  );
  if (runs.isLoading) body = <p className="text-xs text-medium-emphasis">{t("DAILY.LOADING")}</p>;
  else if (runs.isError) body = <p className="text-xs text-medium-emphasis">{t("DASHBOARD.FN_RUNS_FAILED")}</p>;
  else if (items.length === 0) body = <p className="text-xs text-medium-emphasis">{t("DASHBOARD.NO_RUNS")}</p>;
  return (
    <section className="flex flex-col gap-2">
      <h3 className="text-sm font-semibold">{t("DASHBOARD.FN_LATEST_RUNS")}</h3>
      {body}
    </section>
  );
};

const FunctionTrend = ({ functionId, rangeMinutes }: Readonly<{ functionId: string; rangeMinutes: number }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const minutes = detailMinutes(rangeMinutes);
  const stats = useStats(rangeMinutes, functionId);
  const rows = trafficRows(stats.data ?? [], minutes, stepMinutesFor(minutes), stats.dataUpdatedAt);
  const title = t("DASHBOARD.CHART_REQUESTS");
  const series: ISeries[] = [{ key: "perMinute", label: t("DASHBOARD.REQUESTS"), color: "#2563eb" }];
  return (
    <ChartPanel title={title} state={{ isLoading: stats.isLoading, isError: stats.isError, onRetry: () => stats.refetch() }} empty={rows.length === 0}>
      <TimeLines rows={rows} series={series} rangeMinutes={minutes} title={title} />
    </ChartPanel>
  );
};

export interface IFunctionDrillSheetProps {
  functionId: string | null;
  row: IRangeFunction | undefined;
  rangeMinutes: number;
  rangeLabel: string;
  eventsPath: string;
  onClose: () => void;
}

/** One function of the breakdown: its numbers over the range, its calls over time and its latest runs, with links. */
export const FunctionDrillSheet = ({ functionId, row, rangeMinutes, rangeLabel, eventsPath, onClose }: Readonly<IFunctionDrillSheetProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  return (
    <Sheet open={functionId !== null} onOpenChange={(open) => !open && onClose()}>
      <SheetContent className="flex w-full flex-col gap-5 overflow-y-auto sm:max-w-xl">
        {functionId && (
          <>
            <SheetHeader>
              <SheetTitle className="font-mono">{functionId}</SheetTitle>
              <SheetDescription>{t("DASHBOARD.FN_SHEET_TEXT", { range: rangeLabel })}</SheetDescription>
            </SheetHeader>
            <Facts row={row} />
            <FunctionTrend functionId={functionId} rangeMinutes={rangeMinutes} />
            <LatestRuns functionId={functionId} />
            <div className="flex flex-wrap gap-2">
              <Button variant="outline" size="sm" asChild>
                <Link to={scoped(FUNCTION_APP_ROUTES.DETAIL(functionId))}>{t("DASHBOARD.FN_OPEN_CODE")}</Link>
              </Button>
              <Button variant="outline" size="sm" asChild>
                <Link to={eventsPath}>{t("DASHBOARD.FN_OPEN_EVENTS")}</Link>
              </Button>
            </div>
          </>
        )}
      </SheetContent>
    </Sheet>
  );
};

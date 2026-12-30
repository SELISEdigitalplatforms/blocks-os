import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { ChevronRight, RotateCcw } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui-kits/table/table";
import { formatUiNumber } from "@/lib/ui-locale";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { DASH } from "@/modules/logic/function-app/pages/dashboard-page/dashboard-parts";
import { TitleWithHelp } from "@/modules/logic/function-app/pages/dashboard-page/help-tip";
import type { IRangeFunction, IRangeStats } from "@/modules/logic/function-app/utils/range-stats";
import { formatDuration } from "@/modules/logic/lib/format";

/** Rows shown before "Show all". */
export const BREAKDOWN_ROWS = 10;

const percent = (value: number | null) => (value === null ? DASH : `${formatUiNumber(value, { maximumFractionDigits: 1 })}%`);

/** Success share in plain colours: under 95 % warns, under 80 % is an error (text and number, never colour alone). */
const successTone = (value: number | null) => {
  if (value === null || value >= 95) return "";
  return value >= 80 ? "text-warning-800" : "text-error";
};

const Row = ({ row, maxCount, onOpen }: Readonly<{ row: IRangeFunction; maxCount: number; onOpen: (id: string) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const share = maxCount > 0 ? Math.max(2, Math.round((row.count / maxCount) * 100)) : 0;
  return (
    <TableRow>
      <TableCell className="max-w-56">
        <button
          type="button"
          onClick={() => onOpen(row.functionId)}
          aria-label={t("DASHBOARD.FN_OPEN", { name: row.functionId })}
          className="flex w-full min-w-0 items-center gap-1 text-left font-mono text-sm hover:text-primary focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring"
        >
          <span className="truncate" title={row.functionId}>
            {row.functionId}
          </span>
          <ChevronRight className="h-3.5 w-3.5 shrink-0 text-low-emphasis" aria-hidden="true" />
        </button>
      </TableCell>
      <TableCell className="text-sm">
        <div className="flex min-w-20 flex-col gap-1">
          <span>{formatUiNumber(row.count)}</span>
          {row.count > 0 && (
            <span className="h-1 w-full rounded-full bg-muted" aria-hidden="true">
              <span className="block h-1 rounded-full bg-primary" style={{ width: `${share}%` }} />
            </span>
          )}
        </div>
      </TableCell>
      <TableCell className={`text-sm ${successTone(row.successPercent)}`}>{percent(row.successPercent)}</TableCell>
      <TableCell className="text-sm">{row.count > 0 ? formatUiNumber(row.errors) : DASH}</TableCell>
      <TableCell className="text-sm">{row.p50Ms === null ? DASH : formatDuration(row.p50Ms)}</TableCell>
      <TableCell className="text-sm">{row.p95Ms === null ? DASH : formatDuration(row.p95Ms)}</TableCell>
      <TableCell className="hidden text-sm md:table-cell">{row.avgMs === null ? DASH : formatDuration(row.avgMs)}</TableCell>
    </TableRow>
  );
};

const BreakdownTable = ({ rows, onOpen }: Readonly<{ rows: IRangeFunction[]; onOpen: (id: string) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [showAll, setShowAll] = useState(false);
  const shown = showAll ? rows : rows.slice(0, BREAKDOWN_ROWS);
  const maxCount = rows[0]?.count ?? 0;
  return (
    <>
      <Table>
        <TableHeader>
          <TableRow>
            <TableHead>{t("TABLE.FUNCTION")}</TableHead>
            <TableHead>{t("DASHBOARD.KPI_RUNS")}</TableHead>
            <TableHead>{t("DASHBOARD.KPI_SUCCESS")}</TableHead>
            <TableHead>{t("DASHBOARD.KPI_FAILED_RUNS")}</TableHead>
            <TableHead>{t("DASHBOARD.KPI_P50")}</TableHead>
            <TableHead>{t("DASHBOARD.KPI_P95")}</TableHead>
            <TableHead className="hidden md:table-cell">{t("DAILY.AVG")}</TableHead>
          </TableRow>
        </TableHeader>
        <TableBody>
          {shown.map((row) => (
            <Row key={row.functionId} row={row} maxCount={maxCount} onOpen={onOpen} />
          ))}
        </TableBody>
      </Table>
      {rows.length > BREAKDOWN_ROWS && (
        <Button variant="ghost" size="sm" className="self-start" onClick={() => setShowAll(!showAll)}>
          {showAll ? t("DASHBOARD.SHOW_FEWER") : t("DASHBOARD.SHOW_ALL", { count: rows.length })}
        </Button>
      )}
    </>
  );
};

export interface IFunctionBreakdownProps {
  stats: IRangeStats | undefined;
  partial: boolean;
  state: { isLoading: boolean; isError: boolean; onRetry: () => void };
  rangeLabel: string;
  onOpen: (functionId: string) => void;
}

const BreakdownBody = ({ stats, partial, state, onOpen }: Readonly<Omit<IFunctionBreakdownProps, "rangeLabel">>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (state.isLoading) return <Skeleton className="h-40 w-full" />;
  if (state.isError || !stats) {
    return (
      <div className="flex items-center gap-2 text-sm text-medium-emphasis" role="alert">
        <span>{t("DASHBOARD.BREAKDOWN_FAILED")}</span>
        <Button variant="outline" size="sm" className="gap-1.5" onClick={state.onRetry}>
          <RotateCcw className="h-3.5 w-3.5" />
          <span>{t("OS_PAGES.TRY_AGAIN")}</span>
        </Button>
      </div>
    );
  }
  if (partial) return <p className="text-sm text-medium-emphasis">{t("DASHBOARD.BREAKDOWN_NOT_YET")}</p>;
  if (stats.functions.length === 0) return <p className="text-sm text-medium-emphasis">{t("DASHBOARD.BREAKDOWN_EMPTY")}</p>;
  return <BreakdownTable rows={stats.functions} onOpen={onOpen} />;
};

/** Each function over the range, most runs first; a row opens that function's detail (its trend and latest runs). */
export const FunctionBreakdownCard = ({ rangeLabel, ...props }: Readonly<IFunctionBreakdownProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <Card>
      <CardContent className="flex flex-col gap-3 p-5">
        <TitleWithHelp title={t("DASHBOARD.BREAKDOWN_TITLE", { range: rangeLabel })} help={t("DASHBOARD.HELP_BREAKDOWN")} />
        <BreakdownBody {...props} />
      </CardContent>
    </Card>
  );
};

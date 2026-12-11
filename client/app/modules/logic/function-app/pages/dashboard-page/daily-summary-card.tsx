import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui-kits/select/select";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui-kits/table/table";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useDailyStats, useRecentDayStats } from "@/modules/logic/function-app/hooks/use-monitor";
import { DASH } from "@/modules/logic/function-app/pages/dashboard-page/dashboard-parts";
import { DAILY_RANGES, dailyRows, recentDayRows, type DailyRange, type IDailyRow } from "@/modules/logic/function-app/utils/daily-summary";
import { formatDuration } from "@/modules/logic/lib/format";

/** How often today's row (from the minute stats) is read again. */
const RECENT_REFRESH_MS = 60_000;

/** Select value for "all functions" (a function id never has this form). */
const ALL = "__all__";

const DailyTable = ({ rows, oneFunction }: Readonly<{ rows: IDailyRow[]; oneFunction: boolean }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <Table>
      <TableHeader>
        <TableRow>
          <TableHead>{t("DAILY.DAY")}</TableHead>
          <TableHead>{t("DAILY.CALLS")}</TableHead>
          <TableHead>{t("DASHBOARD.ERRORS")}</TableHead>
          <TableHead>{t("DAILY.AVG")}</TableHead>
          {oneFunction && <TableHead>{t("DASHBOARD.P95")}</TableHead>}
          <TableHead>{t("DAILY.TOP_ERROR")}</TableHead>
        </TableRow>
      </TableHeader>
      <TableBody>
        {rows.map((row) => (
          <TableRow key={row.day}>
            <TableCell className="font-mono text-xs">
              <span>{row.day}</span>
              {row.live && <span className="ml-2 font-sans text-low-emphasis">{t("DAILY.SO_FAR")}</span>}
            </TableCell>
            <TableCell className="text-sm">{row.calls}</TableCell>
            <TableCell className="text-sm">{row.errors}</TableCell>
            <TableCell className="text-sm">{formatDuration(row.avgMs)}</TableCell>
            {oneFunction && <TableCell className="text-sm">{formatDuration(row.p95Ms)}</TableCell>}
            <TableCell className="font-mono text-xs">{row.topError ?? DASH}</TableCell>
          </TableRow>
        ))}
      </TableBody>
    </Table>
  );
};

const DailyBody = ({ state, rows, oneFunction, onRetry }: Readonly<{ state: "loading" | "failed" | "ready"; rows: IDailyRow[]; oneFunction: boolean; onRetry: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (state === "loading") return <p className="text-xs text-medium-emphasis">{t("DAILY.LOADING")}</p>;
  if (state === "failed") {
    return (
      <div className="flex items-center gap-2 text-xs text-medium-emphasis" role="alert">
        <span>{t("DAILY.FAILED")}</span>
        <Button variant="outline" size="sm" onClick={onRetry}>
          {t("OS_PAGES.TRY_AGAIN")}
        </Button>
      </div>
    );
  }
  if (rows.length === 0) return <p className="text-xs text-medium-emphasis">{t("DAILY.EMPTY")}</p>;
  return <DailyTable rows={rows} oneFunction={oneFunction} />;
};

/**
 * Daily summary of the runs (kept 365 days): one row per UTC day, all functions added up or one function. Single runs are
 * kept only the project's run retention; older days are only here.
 */
export const DailySummaryCard = ({ functionIds }: Readonly<{ functionIds: string[] }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [range, setRange] = useState<DailyRange>(DAILY_RANGES[0]);
  const [functionId, setFunctionId] = useState<string | null>(null);
  const daily = useDailyStats(range, functionId);
  const recent = useRecentDayStats(functionId, { refetchInterval: RECENT_REFRESH_MS });
  const summarised = dailyRows(daily.data?.items ?? [], functionId !== null);
  // Today (and yesterday until it is summarised after 00:30 UTC) come from the minute stats, so the newest days are never missing.
  const rows = [...recentDayRows(recent.data ?? [], new Set(summarised.map((row) => row.day)), functionId !== null), ...summarised];
  const retention = daily.data?.runsRetentionDays;
  let state: "loading" | "failed" | "ready" = "ready";
  if (daily.isLoading) state = "loading";
  else if (daily.isError) state = "failed";

  return (
    <Card>
      <CardContent className="flex flex-col gap-3 p-5">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <div className="flex flex-col">
            <span className="text-base font-semibold">{t("DAILY.TITLE")}</span>
            {retention ? <span className="text-xs text-medium-emphasis">{t("DAILY.RETENTION_NOTE", { days: retention })}</span> : null}
          </div>
          <div className="flex flex-wrap items-center gap-2">
            <Select value={functionId ?? ALL} onValueChange={(value) => setFunctionId(value === ALL ? null : value)}>
              <SelectTrigger className="w-44 text-xs" aria-label={t("DAILY.FUNCTION")}>
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value={ALL}>{t("DAILY.ALL_FUNCTIONS")}</SelectItem>
                {functionIds.map((id) => (
                  <SelectItem key={id} value={id}>
                    {id}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
            <fieldset className="m-0 flex min-w-0 gap-1 border-0 p-0" aria-label={t("DAILY.RANGE_LABEL")}>
              {DAILY_RANGES.map((days) => (
                <Button key={days} type="button" size="sm" variant={days === range ? "default" : "outline"} aria-pressed={days === range} onClick={() => setRange(days)}>
                  {t("DAILY.RANGE_DAYS", { days })}
                </Button>
              ))}
            </fieldset>
          </div>
        </div>
        <DailyBody state={state} rows={rows} oneFunction={functionId !== null} onRetry={() => daily.refetch()} />
      </CardContent>
    </Card>
  );
};

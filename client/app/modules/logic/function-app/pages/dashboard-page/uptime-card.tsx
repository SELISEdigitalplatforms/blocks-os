import { useT } from "@seliseblocks/genesis-os";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { Button } from "@/components/ui-kits/button/button";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import type { IUptime } from "@/modules/logic/function-app/types/function-app.types";
import { uptimeCells, type IUptimeCell, type UptimeCellState } from "@/modules/logic/function-app/utils/dashboard";
import { formatAbsoluteTime } from "@/modules/logic/functions/utils/format";

const CELL_CLASS: Record<UptimeCellState, string> = {
  up: "bg-green-500",
  down: "bg-red-500",
  partial: "bg-amber-400",
  none: "bg-gray-300 dark:bg-gray-600",
};

const CELL_KEYS: Record<UptimeCellState, string> = {
  up: "DASHBOARD.CELL_UP",
  down: "DASHBOARD.CELL_DOWN",
  partial: "DASHBOARD.CELL_PARTIAL",
  none: "DASHBOARD.CELL_NONE",
};

/** A thin status bar: one cell per bucket, with the time and state in its tooltip. */
export const UptimeBar = ({ cells }: Readonly<{ cells: IUptimeCell[] }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <ul className="m-0 flex h-3 w-full list-none gap-px overflow-hidden rounded-sm p-0" aria-label={t("DASHBOARD.UPTIME_BAR")}>
      {cells.map((cell) => (
        <li
          key={cell.minute}
          data-testid="uptime-cell"
          data-state={cell.state}
          className={`min-w-px flex-1 ${CELL_CLASS[cell.state]}`}
          title={`${formatAbsoluteTime(cell.minute)} · ${t(CELL_KEYS[cell.state], { percent: Math.round(cell.percent ?? 0) })}`}
        />
      ))}
    </ul>
  );
};

interface IUptimeCardProps {
  uptime: IUptime | null | undefined;
  isLoading: boolean;
  isError: boolean;
  onRetry: () => void;
  rangeLabel: string;
}

/** Uptime % of the range (a dash while sleeping or paused) and the status bar. */
export const UptimeCard = ({ uptime, isLoading, isError, onRetry, rangeLabel }: Readonly<IUptimeCardProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const percent = uptime?.uptimePercent ?? null;
  const cells = uptimeCells(uptime?.buckets ?? []);
  let value = "—";
  if (percent !== null) value = `${Math.round(percent * 100) / 100}%`;
  let hint = t("DASHBOARD.UPTIME_HINT", { range: rangeLabel });
  if (uptime && percent === null) hint = t("DASHBOARD.UPTIME_NONE_HINT");
  else if (uptime) hint = `${hint} ${t("DASHBOARD.UPTIME_MINUTES", { up: uptime.upMinutes, counted: uptime.countedMinutes })}`;
  return (
    <Card>
      <CardContent className="flex flex-col gap-2 p-4">
        <span className="text-xs font-medium text-medium-emphasis">{t("DASHBOARD.UPTIME_PERCENT")}</span>
        <span className="text-xl font-semibold tracking-tight">{isLoading ? "…" : value}</span>
        {isError ? (
          <div className="flex items-center gap-2 text-xs text-medium-emphasis" role="alert">
            <span>{t("DASHBOARD.UPTIME_FAILED")}</span>
            <Button variant="outline" size="sm" onClick={onRetry}>
              {t("OS_PAGES.TRY_AGAIN")}
            </Button>
          </div>
        ) : (
          <>
            {cells.length > 0 && <UptimeBar cells={cells} />}
            {!isLoading && <span className="text-xs text-low-emphasis">{hint}</span>}
          </>
        )}
      </CardContent>
    </Card>
  );
};

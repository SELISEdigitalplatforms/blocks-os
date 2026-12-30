import { useT } from "@seliseblocks/genesis-os";
import { Bar, BarChart, CartesianGrid, XAxis, YAxis } from "recharts";
import { ChartContainer, ChartTooltip, ChartTooltipContent, type ChartConfig } from "@/modules/data/components/ui-kits/chart/chart";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { ChartPanel, type IPanelState } from "@/modules/logic/function-app/pages/dashboard-page/dashboard-charts";
import type { IDayRow } from "@/modules/logic/function-app/utils/range-stats";

const OK_COLOR = "#2563eb";
const FAILED_COLOR = "#ef4444";

/** "11.12" for a UTC day `2026-12-11` (the axis); the tooltip shows the full day. */
const dayLabel = (day: string) => `${day.slice(8, 10)}.${day.slice(5, 7)}`;

/** Runs per UTC day of a long range, succeeded and failed stacked (one unit, one axis). */
export const DailyTrendChart = ({ rows, state }: Readonly<{ rows: IDayRow[]; state: IPanelState }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const title = t("DASHBOARD.CHART_RUNS_PER_DAY");
  const config: ChartConfig = {
    ok: { label: t("DASHBOARD.SERIES_SUCCEEDED"), color: OK_COLOR },
    failed: { label: t("DASHBOARD.SERIES_FAILED"), color: FAILED_COLOR },
  };
  const data = rows.map((row) => ({ day: row.day, ok: row.calls - row.errors, failed: row.errors }));
  const empty = rows.every((row) => row.calls === 0);
  const legend = [
    { key: "ok", label: t("DASHBOARD.SERIES_SUCCEEDED"), color: OK_COLOR },
    { key: "failed", label: t("DASHBOARD.SERIES_FAILED"), color: FAILED_COLOR },
  ];
  return (
    <ChartPanel title={title} state={state} empty={empty} legend={legend}>
      <ChartContainer config={config} className="h-48 w-full" aria-label={title}>
        <BarChart data={data} margin={{ left: 4, right: 12, top: 4 }}>
          <CartesianGrid vertical={false} />
          <XAxis dataKey="day" tickLine={false} axisLine={false} tickMargin={8} minTickGap={16} tickFormatter={dayLabel} />
          <YAxis tickLine={false} axisLine={false} width={48} allowDecimals={false} />
          <ChartTooltip content={<ChartTooltipContent labelFormatter={(_, payload) => t("DASHBOARD.DAY_UTC", { day: (payload?.[0]?.payload as { day?: string } | undefined)?.day ?? "" })} />} />
          <Bar dataKey="ok" stackId="runs" fill={OK_COLOR} isAnimationActive={false} />
          <Bar dataKey="failed" stackId="runs" fill={FAILED_COLOR} radius={[4, 4, 0, 0]} isAnimationActive={false} />
        </BarChart>
      </ChartContainer>
    </ChartPanel>
  );
};

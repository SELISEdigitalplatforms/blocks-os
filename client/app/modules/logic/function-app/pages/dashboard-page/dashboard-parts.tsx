import type { ReactNode } from "react";
import { tStatic, useT } from "@seliseblocks/genesis-os";
import { Bar, BarChart, CartesianGrid, XAxis, YAxis } from "recharts";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { ChartContainer, ChartTooltip, ChartTooltipContent, type ChartConfig } from "@/modules/data/components/ui-kits/chart/chart";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import type { IMinutePoint } from "@/modules/logic/function-app/types/function-app.types";
import { peakMinute } from "@/modules/logic/function-app/utils/dashboard";

/** One number of the dashboard: label, value and a short line under it. */
export const StatCard = ({ label, value, hint }: { label: string; value: ReactNode; hint?: string }) => (
  <Card>
    <CardContent className="flex flex-col gap-1 p-4">
      <span className="text-xs font-medium text-medium-emphasis">{label}</span>
      <span className="text-xl font-semibold tracking-tight">{value}</span>
      {hint && <span className="text-xs text-low-emphasis">{hint}</span>}
    </CardContent>
  </Card>
);

const CHART_CONFIG = {
  count: {
    get label() {
      return tStatic(FUNCTION_APP_MODULE, "DASHBOARD.REQUESTS");
    },
    color: "hsl(var(--primary))",
  },
} satisfies ChartConfig;

const timeLabel = (iso: string) => {
  const date = new Date(iso);
  return `${String(date.getHours()).padStart(2, "0")}:${String(date.getMinutes()).padStart(2, "0")}`;
};

/** Requests per minute over the last half hour, all functions together. */
export const RequestsChart = ({ points }: { points: IMinutePoint[] }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const data = points.map((point) => ({ label: timeLabel(point.minute), count: point.count }));
  const peak = peakMinute(points);
  return (
    <Card>
      <CardContent className="flex flex-col gap-3 p-5">
        <div className="flex flex-wrap items-baseline justify-between gap-2">
          <span className="text-base font-semibold">{t("DASHBOARD.CHART_TITLE")}</span>
          {peak && peak.count > 0 && (
            <span className="text-xs text-medium-emphasis">{t("DASHBOARD.PEAK", { count: peak.count, time: timeLabel(peak.minute) })}</span>
          )}
        </div>
        {data.length === 0 ? (
          <p className="py-10 text-center text-sm text-medium-emphasis">{t("DASHBOARD.NO_TRAFFIC")}</p>
        ) : (
          <ChartContainer config={CHART_CONFIG} className="h-48 w-full" aria-label={t("DASHBOARD.CHART_TITLE")}>
            <BarChart data={data} margin={{ left: 4, right: 12, top: 4 }}>
              <CartesianGrid vertical={false} />
              <XAxis dataKey="label" tickLine={false} axisLine={false} tickMargin={8} minTickGap={24} />
              <YAxis tickLine={false} axisLine={false} width={48} allowDecimals={false} />
              <ChartTooltip content={<ChartTooltipContent />} />
              <Bar dataKey="count" name={t("DASHBOARD.REQUESTS")} fill="var(--color-count)" radius={[4, 4, 0, 0]} />
            </BarChart>
          </ChartContainer>
        )}
      </CardContent>
    </Card>
  );
};

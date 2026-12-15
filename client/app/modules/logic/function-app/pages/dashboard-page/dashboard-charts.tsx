import type { ReactNode } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { RotateCcw } from "lucide-react";
import { CartesianGrid, Line, LineChart, ReferenceLine, XAxis, YAxis } from "recharts";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { ChartContainer, ChartTooltip, ChartTooltipContent, type ChartConfig } from "@/modules/data/components/ui-kits/chart/chart";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import type { IMinutePoint, IPodStats } from "@/modules/logic/function-app/types/function-app.types";
import {
  podColor,
  podKey,
  podNames,
  podSeries,
  readySeries,
  stepMinutesFor,
  trafficRows,
  type PodMetric,
} from "@/modules/logic/function-app/utils/dashboard";
import { formatAbsoluteTime } from "@/modules/logic/lib/format";
import { instanceLabel } from "@/modules/logic/function-app/utils/instance-label";

/** What one panel reads from: its query state. */
export interface IPanelState {
  isLoading: boolean;
  isError: boolean;
  onRetry: () => void;
}

export interface ISeries {
  key: string;
  label: string;
  color: string;
  dashed?: boolean;
}

const two = (value: number) => String(value).padStart(2, "0");

/** The axis label of a time: the time of day up to 24 h, day.month and time for longer ranges. */
export const axisLabel = (iso: string, rangeMinutes: number) => {
  const date = new Date(iso);
  const time = `${two(date.getHours())}:${two(date.getMinutes())}`;
  return rangeMinutes > 1440 ? `${two(date.getDate())}.${two(date.getMonth() + 1)} ${time}` : time;
};

const Legend = ({ series }: Readonly<{ series: ISeries[] }>) => (
  <ul className="flex flex-wrap gap-x-4 gap-y-1 text-xs text-medium-emphasis">
    {series.map((item) => (
      <li key={item.key} className="flex min-w-0 items-center gap-1.5">
        <span className="h-0.5 w-4 shrink-0 rounded-sm" style={{ background: item.color }} aria-hidden />
        <span className="max-w-48 truncate font-mono" title={item.label}>
          {item.label}
        </span>
      </li>
    ))}
  </ul>
);

interface IChartPanelProps {
  title: string;
  state: IPanelState;
  empty: boolean;
  children: ReactNode;
  legend?: ISeries[];
}

/** A Grafana-like panel: title, then the chart, or a loading, error (with retry) or empty note. */
export const ChartPanel = ({ title, state, empty, legend, children }: Readonly<IChartPanelProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  let body = children;
  if (state.isLoading) body = <Skeleton className="h-48 w-full" />;
  else if (state.isError) {
    body = (
      <div className="flex h-48 flex-col items-center justify-center gap-2" role="alert">
        <p className="text-sm text-medium-emphasis">{t("DASHBOARD.CHART_FAILED")}</p>
        <Button variant="outline" size="sm" className="gap-1.5" onClick={state.onRetry}>
          <RotateCcw className="h-3.5 w-3.5" />
          <span>{t("OS_PAGES.TRY_AGAIN")}</span>
        </Button>
      </div>
    );
  } else if (empty) body = <p className="flex h-48 items-center justify-center text-center text-sm text-medium-emphasis">{t("DASHBOARD.NO_DATA")}</p>;
  return (
    <Card className="min-w-0">
      <CardContent className="flex flex-col gap-3 p-5">
        <span className="text-base font-semibold">{title}</span>
        {body}
        {legend && !state.isLoading && !state.isError && !empty && <Legend series={legend} />}
      </CardContent>
    </Card>
  );
};

interface ILineProps {
  rows: object[];
  series: ISeries[];
  rangeMinutes: number;
  limit?: { value: number; label: string } | null;
  step?: boolean;
  title: string;
  allowDecimals?: boolean;
}

/** Lines over time. No animation, so a reduced-motion setting is always respected. */
export const TimeLines = ({ rows, series, rangeMinutes, limit, step, title, allowDecimals = true }: Readonly<ILineProps>) => {
  const config: ChartConfig = Object.fromEntries(series.map((item) => [item.key, { label: item.label, color: item.color }]));
  return (
    <ChartContainer config={config} className="h-48 w-full" aria-label={title}>
      <LineChart data={rows} margin={{ left: 4, right: 12, top: 4 }}>
        <CartesianGrid vertical={false} />
        <XAxis dataKey="minute" tickLine={false} axisLine={false} tickMargin={8} minTickGap={32} tickFormatter={(value: string) => axisLabel(value, rangeMinutes)} />
        <YAxis tickLine={false} axisLine={false} width={48} allowDecimals={allowDecimals} domain={[0, (max: number) => Math.max(max, limit?.value ?? 0)]} />
        <ChartTooltip
          content={<ChartTooltipContent labelFormatter={(_, payload) => formatAbsoluteTime((payload?.[0]?.payload as { minute?: string } | undefined)?.minute)} />}
        />
        {limit && <ReferenceLine y={limit.value} stroke="var(--muted-foreground, #888)" strokeDasharray="6 4" label={{ value: limit.label, position: "insideTopRight", fontSize: 11 }} />}
        {series.map((item) => (
          <Line
            key={item.key}
            dataKey={item.key}
            name={item.label}
            type={step ? "stepAfter" : "monotone"}
            stroke={item.color}
            strokeWidth={2}
            strokeDasharray={item.dashed ? "4 3" : undefined}
            dot={false}
            connectNulls={false}
            isAnimationActive={false}
          />
        ))}
      </LineChart>
    </ChartContainer>
  );
};

interface IPodChartsProps {
  stats: IPodStats | null | undefined;
  state: IPanelState;
  rangeMinutes: number;
}

const podLegend = (pods: string[]): ISeries[] => pods.map((pod, index) => ({ key: podKey(index), label: instanceLabel(pod), color: podColor(index) }));

/** CPU and memory, one line per pod with the plan limit as a dashed line; then ready pods and restarts. */
export const PodCharts = ({ stats, state, rangeMinutes }: Readonly<IPodChartsProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const points = stats?.points ?? [];
  const empty = points.length === 0;
  const pods = podNames(points);
  const legend = podLegend(pods);
  const limitLabel = t("DASHBOARD.LIMIT");

  const podPanel = (metric: PodMetric, title: string, limit: number | null | undefined) => (
    <ChartPanel title={title} state={state} empty={empty} legend={legend}>
      <TimeLines rows={podSeries(points, metric, pods)} series={legend} rangeMinutes={rangeMinutes} title={title} limit={limit ? { value: limit, label: limitLabel } : null} />
    </ChartPanel>
  );

  const readyTitle = t("DASHBOARD.CHART_READY");
  const readySeriesList: ISeries[] = [
    { key: "ready", label: t("DASHBOARD.READY_PODS"), color: "#10b981" },
    { key: "restarts", label: t("DASHBOARD.RESTARTS"), color: "#ef4444", dashed: true },
  ];
  return (
    <>
      {podPanel("cpuMillis", t("DASHBOARD.CHART_CPU"), stats?.limits.cpuMillis)}
      {podPanel("memoryMi", t("DASHBOARD.CHART_MEMORY"), stats?.limits.memoryMi)}
      <ChartPanel title={readyTitle} state={state} empty={empty} legend={readySeriesList}>
        <TimeLines rows={readySeries(points)} series={readySeriesList} rangeMinutes={rangeMinutes} title={readyTitle} step />
      </ChartPanel>
    </>
  );
};

interface ITrafficChartsProps {
  points: IMinutePoint[];
  state: IPanelState;
  rangeMinutes: number;
  now: number;
}

/** Requests per minute, latency p50/p95 and error share, from the minute stats of the range. */
export const TrafficCharts = ({ points, state, rangeMinutes, now }: Readonly<ITrafficChartsProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const rows = trafficRows(points, rangeMinutes, stepMinutesFor(rangeMinutes), now);
  const empty = rows.length === 0;
  const requestsTitle = t("DASHBOARD.CHART_REQUESTS");
  const latencyTitle = t("DASHBOARD.CHART_LATENCY");
  const errorsTitle = t("DASHBOARD.CHART_ERRORS");
  const requests: ISeries[] = [{ key: "perMinute", label: t("DASHBOARD.REQUESTS"), color: "#2563eb" }];
  const latency: ISeries[] = [
    { key: "p50Ms", label: "p50", color: "#10b981" },
    { key: "p95Ms", label: "p95", color: "#f59e0b" },
  ];
  const errors: ISeries[] = [{ key: "errorPercent", label: t("DASHBOARD.ERRORS"), color: "#ef4444" }];
  return (
    <>
      <ChartPanel title={requestsTitle} state={state} empty={empty} legend={requests}>
        <TimeLines rows={rows} series={requests} rangeMinutes={rangeMinutes} title={requestsTitle} />
      </ChartPanel>
      <ChartPanel title={latencyTitle} state={state} empty={empty} legend={latency}>
        <TimeLines rows={rows} series={latency} rangeMinutes={rangeMinutes} title={latencyTitle} />
      </ChartPanel>
      <ChartPanel title={errorsTitle} state={state} empty={empty} legend={errors}>
        <TimeLines rows={rows} series={errors} rangeMinutes={rangeMinutes} title={errorsTitle} />
      </ChartPanel>
    </>
  );
};

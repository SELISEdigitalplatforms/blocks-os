import { useEffect, useState, type ReactNode } from "react";
import { tStatic, useT } from "@seliseblocks/genesis-os";
import { Bar, BarChart, CartesianGrid, XAxis, YAxis } from "recharts";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { ChartContainer, ChartTooltip, ChartTooltipContent, type ChartConfig } from "@/modules/data/components/ui-kits/chart/chart";
import { FUNCTION_APP_MODULE, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import type { ILivePod, IFunctionRun, IMinutePoint, ITenantLive, TenantState } from "@/modules/logic/function-app/types/function-app.types";
import { peakMinute, uptimeOf, type IPodUsage, type UptimeUnit } from "@/modules/logic/function-app/utils/dashboard";

/** A run's result as an OS badge: HTTP status and succeeded / failed. */
export const RunOutcome = ({ run }: Readonly<{ run: Pick<IFunctionRun, "status" | "httpStatus"> }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const label = run.status === "ok" ? t("RUNS.SUCCEEDED") : t("RUNS.FAILED");
  return (
    <Badge variant={run.status === "ok" ? "success" : "error"} className="w-fit rounded-md">
      {run.httpStatus ? `${run.httpStatus} · ${label}` : label}
    </Badge>
  );
};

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

const REQUESTS_KEY = "DASHBOARD.REQUESTS";

const CHART_CONFIG = {
  count: {
    get label() {
      return tStatic(FUNCTION_APP_MODULE, REQUESTS_KEY);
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
              <Bar dataKey="count" name={t(REQUESTS_KEY)} fill="var(--color-count)" radius={[4, 4, 0, 0]} />
            </BarChart>
          </ChartContainer>
        )}
      </CardContent>
    </Card>
  );
};

export const DASH = "—";

const STATE_KEYS: Record<TenantState, string> = {
  running: "DASHBOARD.STATE_RUNNING",
  sleeping: "DASHBOARD.STATE_SLEEPING",
  starting: "DASHBOARD.STATE_STARTING",
  paused: "DASHBOARD.STATE_PAUSED",
  failed: "DASHBOARD.STATE_FAILED",
  none: "DASHBOARD.STATE_NONE",
};

const UPTIME_KEYS: Record<UptimeUnit, string> = {
  minutes: "OS_PAGES.UPTIME_MINUTES",
  hours: "OS_PAGES.UPTIME_HOURS",
  days: "OS_PAGES.UPTIME_DAYS",
};

/** The current time, refreshed every minute (for "up 6 h"). */
const useMinuteClock = () => {
  const [now, setNow] = useState(Date.now);
  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now()), 60_000);
    return () => clearInterval(timer);
  }, []);
  return now;
};

interface IStatGridProps {
  state: TenantState | undefined;
  live: ITenantLive | null;
  usage: IPodUsage;
  deployedCommit: string | null | undefined;
  planLabel: string;
}

/** The eight numbers on top of the dashboard: state, uptime, CPU, memory, requests, p95, errors, waiting events. */
export const StatGrid = ({ state, live, usage, deployedCommit, planLabel }: Readonly<IStatGridProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const now = useMinuteClock();
  const traffic = live?.traffic ?? null;
  const stopped = state === "paused" || state === "sleeping";
  const uptime = stopped ? null : uptimeOf(usage.oldestStart, now);
  return (
    <div className="grid grid-cols-2 gap-3 md:grid-cols-4">
      <StatCard label={t("DASHBOARD.STATE")} value={state ? t(STATE_KEYS[state]) : DASH} hint={[shortId(deployedCommit), planLabel].filter(Boolean).join(" · ")} />
      <StatCard
        label={t("OS_PAGES.UPTIME")}
        value={uptime ? t(UPTIME_KEYS[uptime.unit], { count: uptime.count }) : DASH}
        hint={stopped ? undefined : t("OS_PAGES.RESTARTS", { count: usage.restarts })}
      />
      <StatCard label={t("DASHBOARD.CPU")} value={usage.cpuPercent === null ? DASH : `${usage.cpuPercent}%`} hint={t("OS_PAGES.LAST_5_MIN")} />
      <StatCard
        label={t("DASHBOARD.MEMORY")}
        value={usage.memoryUsedMi === null ? DASH : `${Math.round(usage.memoryUsedMi)} MB`}
        hint={usage.memoryLimitMi ? t("DASHBOARD.OF_MB", { limit: usage.memoryLimitMi }) : undefined}
      />
      <StatCard label={t(REQUESTS_KEY)} value={traffic ? `${traffic.requestsPerSecond}/s` : DASH} hint={t("DASHBOARD.LAST_MINUTE")} />
      <StatCard label={t("DASHBOARD.P95")} value={traffic ? `${traffic.p95Ms} ms` : DASH} hint={traffic ? t("DASHBOARD.P50", { ms: traffic.p50Ms }) : undefined} />
      <StatCard label={t("DASHBOARD.ERRORS")} value={traffic ? `${traffic.errorPercent}%` : DASH} hint={t("DASHBOARD.LAST_MINUTE")} />
      <StatCard label={t("DASHBOARD.WAITING")} value={live?.backlog ?? DASH} hint={t("DASHBOARD.WAITING_HINT")} />
    </div>
  );
};

/** The running pods: name, phase and the Node version each one runs (a dash when the service did not report it). */
export const PodsCard = ({ pods }: Readonly<{ pods: ILivePod[] }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <Card>
      <CardContent className="flex flex-col gap-2 p-5">
        <span className="text-base font-semibold">{t("DASHBOARD.PODS")}</span>
        {pods.length === 0 && <p className="text-xs text-medium-emphasis">{t("DASHBOARD.NO_PODS")}</p>}
        <ul className="flex flex-col gap-1.5 text-sm">
          {pods.map((pod) => (
            <li key={pod.name} className="flex items-center gap-3">
              <span className="min-w-0 flex-1 truncate font-mono text-xs">{pod.name}</span>
              <span className="text-xs text-medium-emphasis">{pod.phase}</span>
              <span className="text-xs text-low-emphasis">{pod.nodeVersion ? t("DASHBOARD.NODE_VERSION", { version: pod.nodeVersion }) : DASH}</span>
            </li>
          ))}
        </ul>
      </CardContent>
    </Card>
  );
};

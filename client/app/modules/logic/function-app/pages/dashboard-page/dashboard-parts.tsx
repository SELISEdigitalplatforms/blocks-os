import { useEffect, useState, type ReactNode } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { FUNCTION_APP_MODULE, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import type { ILivePod, IFunctionRun, ITenantLive, TenantState } from "@/modules/logic/function-app/types/function-app.types";
import { uptimeOf, type IPodUsage, type UptimeUnit } from "@/modules/logic/function-app/utils/dashboard";
import { instanceLabel } from "@/modules/logic/function-app/utils/instance-label";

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
  /** Blocks API for ctx.blocks: set or not; undefined = the service did not say. */
  blocksApi?: boolean;
}

/** The eight numbers on top of the dashboard: state, uptime, CPU, memory, requests, p95, errors, waiting events. */
export const StatGrid = ({ state, live, usage, deployedCommit, planLabel, blocksApi }: Readonly<IStatGridProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const now = useMinuteClock();
  const traffic = live?.traffic ?? null;
  const stopped = state === "paused" || state === "sleeping";
  const uptime = stopped ? null : uptimeOf(usage.oldestStart, now);
  const blocksApiKey = blocksApi ? "DASHBOARD.BLOCKS_API_SET" : "DASHBOARD.BLOCKS_API_NOT_SET";
  const blocksApiLabel = blocksApi === undefined ? "" : t(blocksApiKey);
  return (
    <div className="grid grid-cols-2 gap-3 md:grid-cols-4">
      <StatCard label={t("DASHBOARD.STATE")} value={state ? t(STATE_KEYS[state]) : DASH} hint={[shortId(deployedCommit), planLabel, blocksApiLabel].filter(Boolean).join(" · ")} />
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

/** The running instances: "Instance N" (never the platform name), phase and Node version. A row opens the detail. */
export const PodsCard = ({ pods, onSelect }: Readonly<{ pods: ILivePod[]; onSelect: (name: string) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <Card>
      <CardContent className="flex flex-col gap-2 p-5">
        <span className="text-base font-semibold">{t("DASHBOARD.PODS")}</span>
        {pods.length === 0 && <p className="text-xs text-medium-emphasis">{t("DASHBOARD.NO_PODS")}</p>}
        <ul className="flex flex-col gap-1 text-sm">
          {pods.map((pod) => (
            <li key={pod.name}>
              <button
                type="button"
                aria-label={t("DASHBOARD.POD_OPEN", { name: instanceLabel(pod.name) })}
                onClick={() => onSelect(pod.name)}
                className="flex w-full min-w-0 items-center gap-3 rounded-md px-2 py-1.5 text-left hover:bg-muted focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring"
              >
                <span className="min-w-0 flex-1 truncate text-xs" title={instanceLabel(pod.name)}>{instanceLabel(pod.name)}</span>
                <span className="shrink-0 text-xs text-medium-emphasis">{pod.phase}</span>
                <span className="hidden shrink-0 text-xs text-low-emphasis sm:inline">{pod.nodeVersion ? t("DASHBOARD.NODE_VERSION", { version: pod.nodeVersion }) : DASH}</span>
              </button>
            </li>
          ))}
        </ul>
      </CardContent>
    </Card>
  );
};

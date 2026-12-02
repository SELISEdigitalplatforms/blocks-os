import type { IAuditEvent, IMinutePoint, IPodEvent, ITenantLive, ITenantPlan } from "@/modules/logic/function-app/types/function-app.types";

/** CPU quantity (`150m`, `1`, `0.5`) in millicores (same rule as the service contract). */
export const cpuMillis = (quantity: string) => (quantity.endsWith("m") ? Number(quantity.slice(0, -1)) : Math.round(Number(quantity) * 1000));

/** Memory quantity (`300Mi`, `1Gi`) in MiB. */
export const memoryMi = (quantity: string) => (quantity.endsWith("Gi") ? Number(quantity.slice(0, -2)) * 1024 : Number(quantity.slice(0, -2)));

export interface IPodUsage {
  ready: number;
  total: number;
  restarts: number;
  /** Percent of the CPU limit of the running pods; null without metrics. */
  cpuPercent: number | null;
  memoryUsedMi: number | null;
  memoryLimitMi: number | null;
  /** Start time of the oldest running pod. */
  oldestStart: string | null;
}

const sumKnown = (values: (number | null)[]) => {
  const known = values.filter((value): value is number => value !== null);
  return known.length ? known.reduce((sum, value) => sum + value, 0) : null;
};

/** What the pod cards show: readiness, restarts, CPU and memory against the plan's limits. */
export const podUsage = (live: ITenantLive | null, plan: ITenantPlan | undefined): IPodUsage => {
  const pods = live?.pods ?? [];
  const cpu = sumKnown(pods.map((pod) => pod.cpuMillis));
  const memory = sumKnown(pods.map((pod) => pod.memoryMi));
  const cpuLimit = plan ? cpuMillis(plan.size.cpuLimit) * Math.max(1, pods.length) : null;
  const starts = pods.map((pod) => pod.startedAt).filter((value): value is string => !!value).sort((a, b) => a.localeCompare(b));
  return {
    ready: pods.filter((pod) => pod.ready).length,
    total: pods.length,
    restarts: pods.reduce((sum, pod) => sum + pod.restarts, 0),
    cpuPercent: cpu !== null && cpuLimit ? Math.round((cpu / cpuLimit) * 100) : null,
    memoryUsedMi: memory,
    memoryLimitMi: plan ? memoryMi(plan.size.memoryLimit) * Math.max(1, pods.length) : null,
    oldestStart: starts[0] ?? null,
  };
};

export interface IFunctionLoad {
  perMinute: number;
  p95Ms: number | null;
  errorPercent: number | null;
}

/** One function's load over the given minutes: average calls per minute, worst p95, error share. */
export const functionLoad = (points: readonly IMinutePoint[], minutes: number): IFunctionLoad => {
  const count = points.reduce((sum, point) => sum + point.count, 0);
  const errors = points.reduce((sum, point) => sum + point.errors, 0);
  return {
    perMinute: Math.round(count / Math.max(1, minutes)),
    p95Ms: count ? Math.max(...points.filter((point) => point.count > 0).map((point) => point.p95Ms)) : null,
    errorPercent: count ? Math.round((errors / count) * 1000) / 10 : null,
  };
};

/** The minute with the most calls, for "peak 2,410 at 13:51". */
export const peakMinute = (points: readonly IMinutePoint[]) =>
  points.reduce<IMinutePoint | null>((best, point) => (best === null || point.count > best.count ? point : best), null);

export interface ITimelineEvent {
  id: string;
  at: string;
  text: string;
  warn: boolean;
}

/** Pod events and audit events in one list, newest first. */
export const timeline = (podEvents: readonly IPodEvent[], audit: readonly IAuditEvent[], limit = 8): ITimelineEvent[] =>
  [
    ...podEvents.map((event) => ({
      id: `pod-${event.id}`,
      at: event.at,
      text: [event.reason, event.message].filter(Boolean).join(": "),
      warn: event.kind.toLowerCase() === "warning",
    })),
    ...audit.map((event) => ({
      id: `audit-${event.id}`,
      at: event.at,
      text: [event.type, event.actor].filter(Boolean).join(" · "),
      warn: false,
    })),
  ]
    .sort((a, b) => b.at.localeCompare(a.at))
    .slice(0, limit);

export type UptimeUnit = "minutes" | "hours" | "days";

/** How long the oldest running instance is up, in the biggest fitting unit ("6 h"); null when nothing runs. */
export const uptimeOf = (since: string | null, now: number): { unit: UptimeUnit; count: number } | null => {
  if (!since) return null;
  const minutes = Math.max(0, Math.floor((now - new Date(since).getTime()) / 60_000));
  if (Number.isNaN(minutes)) return null;
  if (minutes < 60) return { unit: "minutes", count: minutes };
  if (minutes < 60 * 24) return { unit: "hours", count: Math.floor(minutes / 60) };
  return { unit: "days", count: Math.floor(minutes / (60 * 24)) };
};

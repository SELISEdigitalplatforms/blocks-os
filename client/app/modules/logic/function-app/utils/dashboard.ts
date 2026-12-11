import type { IAuditEvent, IMinutePoint, IPodEvent, IPodStatPoint, ITenantLive, ITenantPlan, IUptimeBucket } from "@/modules/logic/function-app/types/function-app.types";
import { auditWho, instanceNumber, podEventText } from "@/modules/logic/function-app/utils/instance-label";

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
  /** Expected (a health check failing during start or sleep): grey, not a warning. */
  muted?: boolean;
  /** Many background events failed: the line opens the Events tab (Failed). */
  failedEvents?: boolean;
}

/** The service's alert when more than 50 background events failed in an hour. */
const FAILED_EVENTS_KIND = "dead-letters";
const PROBLEM_KINDS: ReadonlySet<string> = new Set(["oom-killed", "restart", "evicted", "image-pull-error", "probe-failed", FAILED_EVENTS_KIND]);

/** Pod events and audit events in one list, newest first. */
export const timeline = (podEvents: readonly IPodEvent[], audit: readonly IAuditEvent[], limit = 8): ITimelineEvent[] =>
  [
    ...podEvents.map((event) => ({
      id: `pod-${event.id}`,
      at: event.at,
      text: podEventText(event),
      warn: PROBLEM_KINDS.has(event.kind) && !event.normal,
      ...(event.normal ? { muted: true } : {}),
      ...(event.kind === FAILED_EVENTS_KIND ? { failedEvents: true } : {}),
    })),
    ...audit.map((event) => ({
      id: `audit-${event.id}`,
      at: event.at,
      text: [event.type, auditWho(event)].filter(Boolean).join(" · "),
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

export type RangeId = "1h" | "6h" | "24h" | "7d";

/** The time ranges of the dashboard picker; the first is the default. */
export const RANGES: readonly { id: RangeId; minutes: number }[] = [
  { id: "1h", minutes: 60 },
  { id: "6h", minutes: 360 },
  { id: "24h", minutes: 1440 },
  { id: "7d", minutes: 10080 },
];

/** The range of the `range` search param; an unknown or missing value is the default (1 h). */
export const parseRange = (value: string | null | undefined) => RANGES.find((range) => range.id === value) ?? RANGES[0];

/** How often the charts read again: every 30 s up to 6 h, slower for longer ranges. */
export const refreshMsFor = (minutes: number) => {
  if (minutes <= 360) return 30_000;
  return minutes <= 1440 ? 60_000 : 300_000;
};

/** Minutes per chart point, so a chart never has more than `maxPoints` points. */
export const stepMinutesFor = (rangeMinutes: number, maxPoints = 120) => Math.max(1, Math.ceil(rangeMinutes / maxPoints));

export interface ITrafficRow {
  minute: string;
  /** Calls per minute (average over the step). */
  perMinute: number;
  p50Ms: number;
  p95Ms: number;
  errorPercent: number | null;
}

const round1 = (value: number) => Math.round(value * 10) / 10;

/**
 * Minute stats grouped into steps of `stepMinutes` for the charts: calls per minute, count-weighted p50, worst p95, error
 * share. Steps without calls are filled (0 calls, no latency), so a quiet hour is a flat line and not a gap.
 * No points at all gives no rows (the chart shows its empty state).
 */
export const trafficRows = (points: readonly IMinutePoint[], rangeMinutes: number, stepMinutes: number, now: number): ITrafficRow[] => {
  if (points.length === 0) return [];
  const stepMs = stepMinutes * 60_000;
  const groups = new Map<number, { count: number; errors: number; p50Sum: number; p95Max: number }>();
  for (const point of points) {
    const key = Math.floor(new Date(point.minute).getTime() / stepMs) * stepMs;
    const group = groups.get(key) ?? { count: 0, errors: 0, p50Sum: 0, p95Max: 0 };
    group.count += point.count;
    group.errors += point.errors;
    group.p50Sum += point.p50Ms * point.count;
    group.p95Max = Math.max(group.p95Max, point.count > 0 ? point.p95Ms : 0);
    groups.set(key, group);
  }
  const first = Math.floor((now - rangeMinutes * 60_000) / stepMs) * stepMs;
  const last = Math.floor(now / stepMs) * stepMs;
  const rows: ITrafficRow[] = [];
  for (let at = first; at <= last; at += stepMs) {
    const group = groups.get(at);
    rows.push({
      minute: new Date(at).toISOString(),
      perMinute: group ? round1(group.count / stepMinutes) : 0,
      p50Ms: group?.count ? Math.round(group.p50Sum / group.count) : 0,
      p95Ms: group?.p95Max ?? 0,
      errorPercent: group?.count ? round1((group.errors / group.count) * 100) : null,
    });
  }
  return rows;
};

export type PodMetric = "cpuMillis" | "memoryMi";

/** Instance ids in "Instance N" order; the index is the instance's colour in every chart. */
export const podNames = (points: readonly IPodStatPoint[]) => [...new Set(points.map((point) => point.pod))].sort((a, b) => instanceNumber(a) - instanceNumber(b));

/** The data key of the pod at this index (pod names can hold dots and dashes, so they are not used as keys). */
export const podKey = (index: number) => `p${index}`;

const POD_COLORS = ["#2563eb", "#f59e0b", "#10b981", "#a855f7", "#ef4444", "#06b6d4", "#ec4899", "#84cc16"];

/** The colour of the pod at this index; the same pod has the same colour in all charts. */
export const podColor = (index: number) => POD_COLORS[index % POD_COLORS.length];

export interface IPodRow {
  minute: string;
  [key: string]: number | string | null;
}

/** One row per minute, one column per pod (null = no metric, the line has a gap). */
export const podSeries = (points: readonly IPodStatPoint[], metric: PodMetric, pods: readonly string[]): IPodRow[] => {
  const index = new Map(pods.map((pod, position) => [pod, position]));
  const rows = new Map<string, IPodRow>();
  for (const point of points) {
    const position = index.get(point.pod);
    if (position === undefined) continue;
    const row = rows.get(point.minute) ?? { minute: point.minute };
    const value = point[metric];
    row[podKey(position)] = value === null ? null : round1(value);
    rows.set(point.minute, row);
  }
  return [...rows.values()].sort((a, b) => a.minute.localeCompare(b.minute));
};

export interface IReadyRow {
  minute: string;
  /** Pods that were ready (a pod ready for half the step counts 0.5). */
  ready: number;
  restarts: number;
}

/** Ready pods and restarts per minute, all pods together. */
export const readySeries = (points: readonly IPodStatPoint[]): IReadyRow[] => {
  const rows = new Map<string, IReadyRow>();
  for (const point of points) {
    const row = rows.get(point.minute) ?? { minute: point.minute, ready: 0, restarts: 0 };
    row.ready = Math.round((row.ready + point.ready) * 100) / 100;
    row.restarts += point.restarts;
    rows.set(point.minute, row);
  }
  return [...rows.values()].sort((a, b) => a.minute.localeCompare(b.minute));
};

export type UptimeCellState = "up" | "down" | "partial" | "none";

export interface IUptimeCell {
  minute: string;
  state: UptimeCellState;
  percent: number | null;
}

/** One cell per bucket: up (100%), down (0%), partial (between) or none (sleeping or paused, not counted). */
export const uptimeCells = (buckets: readonly IUptimeBucket[]): IUptimeCell[] =>
  buckets.map((bucket) => {
    const percent = bucket.upPercent;
    let state: UptimeCellState = "partial";
    if (percent === null) state = "none";
    else if (percent >= 100) state = "up";
    else if (percent <= 0) state = "down";
    return { minute: bucket.minute, state, percent };
  });

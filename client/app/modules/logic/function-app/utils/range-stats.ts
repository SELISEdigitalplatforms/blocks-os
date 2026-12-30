import type { IMinutePoint, IRunDailyPoint } from "@/modules/logic/function-app/types/function-app.types";
import type { IStatsSummary, IStatsTotals } from "@/modules/logic/function-app/types/dashboard.types";
import { DETAIL_MAX_MINUTES } from "@/modules/logic/function-app/utils/dashboard";

const MINUTE_MS = 60_000;
const DAY_MS = 24 * 60 * MINUTE_MS;
/** Days the minute stats cover in a long range: today (UTC) and the 6 days before it. */
const DETAIL_DAYS = DETAIL_MAX_MINUTES / (24 * 60);

const minuteIso = (ms: number) => new Date(Math.floor(ms / MINUTE_MS) * MINUTE_MS).toISOString();
const dayOf = (ms: number) => new Date(ms).toISOString().slice(0, 10);
const utcDayStart = (ms: number) => Math.floor(ms / DAY_MS) * DAY_MS;

/**
 * What one range reads. Up to 7 days: the minute stats of the last `minutes` (`from`/`to`, minute aligned, the running
 * minute included). Longer: the minute stats from 00:00 UTC six days ago, and the daily summary (UTC days) before that.
 */
export interface IRangeWindow {
  from: string;
  to: string;
  daily: { from: string; to: string } | null;
}

export const rangeWindow = (rangeMinutes: number, now: number): IRangeWindow => {
  const to = minuteIso(now + MINUTE_MS);
  if (rangeMinutes <= DETAIL_MAX_MINUTES) return { from: minuteIso(now - rangeMinutes * MINUTE_MS), to, daily: null };
  const today = utcDayStart(now);
  const detailStart = today - (DETAIL_DAYS - 1) * DAY_MS;
  const days = Math.round(rangeMinutes / (24 * 60));
  return {
    from: new Date(detailStart).toISOString(),
    to,
    daily: { from: dayOf(today - (days - 1) * DAY_MS), to: dayOf(detailStart - DAY_MS) },
  };
};

/** Numbers of one function (or the whole project) over the range. p50/p95 null without calls. */
export interface IRangeNumbers {
  count: number;
  errors: number;
  avgMs: number | null;
  p50Ms: number | null;
  p95Ms: number | null;
  /** Share of calls that did not fail, 0.1 % steps; null without calls. */
  successPercent: number | null;
}

export interface IRangeFunction extends IRangeNumbers {
  functionId: string;
}

export interface IRangeStats {
  total: IRangeNumbers;
  functions: IRangeFunction[];
  /** p50/p95 cover only the last 7 days (older days keep no latency histogram). */
  percentilesLastDaysOnly: boolean;
}

interface ISum {
  count: number;
  errors: number;
  totalMs: number;
  p50Ms: number | null;
  p95Ms: number | null;
}

const round1 = (value: number) => Math.round(value * 10) / 10;

export const successPercent = (count: number, errors: number): number | null => (count > 0 ? round1(((count - errors) / count) * 100) : null);

const numbersOf = (sum: ISum): IRangeNumbers => ({
  count: sum.count,
  errors: sum.errors,
  avgMs: sum.count > 0 ? round1(sum.totalMs / sum.count) : null,
  p50Ms: sum.count > 0 ? sum.p50Ms : null,
  p95Ms: sum.count > 0 ? sum.p95Ms : null,
  successPercent: successPercent(sum.count, sum.errors),
});

const fromTotals = (totals: IStatsTotals): ISum => ({
  count: totals.count,
  errors: totals.errors,
  totalMs: totals.avgMs * totals.count,
  p50Ms: totals.count > 0 ? totals.p50Ms : null,
  p95Ms: totals.count > 0 ? totals.p95Ms : null,
});

const addDaily = (sum: ISum | undefined, day: IRunDailyPoint): ISum => ({
  count: (sum?.count ?? 0) + day.calls,
  errors: (sum?.errors ?? 0) + day.errors,
  totalMs: (sum?.totalMs ?? 0) + day.avgMs * day.calls,
  p50Ms: sum?.p50Ms ?? null,
  p95Ms: sum?.p95Ms ?? null,
});

/**
 * The range's numbers: the minute-stats summary, plus (30 days) the daily summary of the older days. Functions are the ones
 * that ran, most calls first, then the `known` functions of the workspace that did not run (0 calls), by name.
 */
export const rangeStats = (summary: IStatsSummary | null | undefined, daily: readonly IRunDailyPoint[], known: readonly string[]): IRangeStats => {
  const byFunction = new Map<string, ISum>();
  for (const item of summary?.functions ?? []) byFunction.set(item.functionId, fromTotals(item));
  let total: ISum = summary ? fromTotals(summary.total) : { count: 0, errors: 0, totalMs: 0, p50Ms: null, p95Ms: null };
  let olderCalls = 0;
  for (const day of daily) {
    byFunction.set(day.functionId, addDaily(byFunction.get(day.functionId), day));
    total = addDaily(total, day);
    olderCalls += day.calls;
  }
  for (const id of known) if (!byFunction.has(id)) byFunction.set(id, { count: 0, errors: 0, totalMs: 0, p50Ms: null, p95Ms: null });
  const functions = [...byFunction.entries()]
    .map(([functionId, sum]) => ({ functionId, ...numbersOf(sum) }))
    .sort((a, b) => b.count - a.count || a.functionId.localeCompare(b.functionId));
  return { total: numbersOf(total), functions, percentilesLastDaysOnly: olderCalls > 0 };
};

export interface IDayRow {
  /** UTC day, `YYYY-MM-DD`. */
  day: string;
  calls: number;
  errors: number;
}

/**
 * One row per UTC day of a long range, oldest first, every day present (0 when nothing ran): the daily summary for the
 * older days, the minute stats (summed per UTC day) for the last 7 days, so today and yesterday are never missing.
 */
export const dayRows = (daily: readonly IRunDailyPoint[], minutes: readonly IMinutePoint[], rangeMinutes: number, now: number): IDayRow[] => {
  const window = rangeWindow(rangeMinutes, now);
  const detailFrom = Date.parse(window.from);
  const rows = new Map<string, IDayRow>();
  const add = (day: string, calls: number, errors: number) => {
    const row = rows.get(day) ?? { day, calls: 0, errors: 0 };
    row.calls += calls;
    row.errors += errors;
    rows.set(day, row);
  };
  for (const item of daily) if (Date.parse(`${item.day}T00:00:00Z`) < detailFrom) add(item.day, item.calls, item.errors);
  for (const point of minutes) {
    const at = Date.parse(point.minute);
    if (at >= detailFrom) add(dayOf(at), point.count, point.errors);
  }
  const days = Math.round(rangeMinutes / (24 * 60));
  const today = utcDayStart(now);
  return Array.from({ length: days }, (_, index) => {
    const day = dayOf(today - (days - 1 - index) * DAY_MS);
    return rows.get(day) ?? { day, calls: 0, errors: 0 };
  });
};

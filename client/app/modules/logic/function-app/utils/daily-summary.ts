import type { IRunDailyPoint } from "@/modules/logic/function-app/types/function-app.types";

const DAY_MS = 24 * 3600_000;

/** Day ranges of the daily summary card (the summary is kept 365 days). */
export const DAILY_RANGES = [30, 90, 365] as const;
export type DailyRange = (typeof DAILY_RANGES)[number];

/** The last `days` UTC days, today included, as `YYYY-MM-DD`. */
export const lastDays = (now: number, days: number): { from: string; to: string } => {
  const today = Math.floor(now / DAY_MS) * DAY_MS;
  return { from: new Date(today - (days - 1) * DAY_MS).toISOString().slice(0, 10), to: new Date(today).toISOString().slice(0, 10) };
};

/** One day of the card: the functions of that day added up. p95 only for one function (percentiles do not add up). */
export interface IDailyRow {
  day: string;
  calls: number;
  errors: number;
  avgMs: number;
  p95Ms: number | null;
  topError: string | null;
}

/** Adds up the functions of each day (average weighted by calls), newest day first. */
export const dailyRows = (items: IRunDailyPoint[], oneFunction: boolean): IDailyRow[] => {
  const days = new Map<string, IRunDailyPoint[]>();
  for (const item of items) days.set(item.day, [...(days.get(item.day) ?? []), item]);
  return [...days.entries()]
    .sort(([a], [b]) => b.localeCompare(a))
    .map(([day, points]) => {
      const calls = points.reduce((sum, point) => sum + point.calls, 0);
      const totalMs = points.reduce((sum, point) => sum + point.avgMs * point.calls, 0);
      const codes = new Map<string, number>();
      for (const error of points.flatMap((point) => point.topErrors)) codes.set(error.code, (codes.get(error.code) ?? 0) + error.count);
      const top = [...codes.entries()].sort((a, b) => b[1] - a[1] || a[0].localeCompare(b[0]))[0];
      return {
        day,
        calls,
        errors: points.reduce((sum, point) => sum + point.errors, 0),
        avgMs: calls > 0 ? Math.round((totalMs / calls) * 10) / 10 : 0,
        p95Ms: oneFunction ? (points[0]?.p95Ms ?? null) : null,
        topError: top ? top[0] : null,
      };
    });
};

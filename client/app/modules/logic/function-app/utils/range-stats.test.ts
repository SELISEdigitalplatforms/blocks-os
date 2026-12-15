import { describe, expect, it } from "vitest";
import type { IMinutePoint, IRunDailyPoint } from "@/modules/logic/function-app/types/function-app.types";
import type { IStatsSummary } from "@/modules/logic/function-app/types/dashboard.types";
import { dayRows, rangeStats, rangeWindow } from "@/modules/logic/function-app/utils/range-stats";

const NOW = Date.parse("2026-12-11T10:15:42Z");
const FIRST_DAY = "2026-11-12";
const DETAIL_FIRST_DAY = "2026-12-05";

const totals = (count: number, errors: number, p50Ms = 10, p95Ms = 50, avgMs = 12) => ({ count, errors, coldStarts: 0, avgMs, maxMs: 90, p50Ms, p95Ms });

const summary = (functions: Array<{ functionId: string; count: number; errors: number }>): IStatsSummary => {
  const count = functions.reduce((sum, item) => sum + item.count, 0);
  const errors = functions.reduce((sum, item) => sum + item.errors, 0);
  return { from: "", to: "", total: totals(count, errors), functions: functions.map((item) => ({ functionId: item.functionId, ...totals(item.count, item.errors) })) };
};

const daily = (day: string, functionId: string, calls: number, errors: number): IRunDailyPoint => ({ day, functionId, calls, errors, avgMs: 20, p95Ms: 80, topErrors: [], triggers: {} });

const minute = (at: string, count: number, errors = 0): IMinutePoint =>
  ({ minute: at, count, errors, coldStarts: 0, avgMs: 10, maxMs: 10, p50Ms: 10, p95Ms: 10, bytesIn: 0, bytesOut: 0, logsDropped: 0 }) as IMinutePoint;

describe("rangeWindow", () => {
  it("Upto7Days_LastMinutes_RunningMinuteIncluded_NoDailyPart", () => {
    expect(rangeWindow(60, NOW)).toEqual({ from: "2026-12-11T09:15:00.000Z", to: "2026-12-11T10:16:00.000Z", daily: null });
  });

  it("ThirtyDays_MinuteStatsFromUtcMidnightSixDaysAgo_DailySummaryForTheOlderDays", () => {
    // Minute stats are kept 7 days, so the window must stay within 7 days, and the two parts must not overlap or leave a gap.
    const window = rangeWindow(43200, NOW);
    expect(window.from).toBe("2026-12-05T00:00:00.000Z");
    expect(window.daily).toEqual({ from: FIRST_DAY, to: "2026-12-04" });
    expect(Date.parse(window.to) - Date.parse(window.from)).toBeLessThanOrEqual(7 * 24 * 3600_000);
  });

  it("ThirtyDays_LastMinuteOfTheDay_StillWithinSevenDays", () => {
    const late = Date.parse("2026-12-11T23:59:30Z");
    const window = rangeWindow(43200, late);
    expect(Date.parse(window.to) - Date.parse(window.from)).toBeLessThanOrEqual(7 * 24 * 3600_000);
  });
});

describe("rangeStats", () => {
  it("SuccessRate_FromRunsAndErrors_FunctionsMostRunsFirst", () => {
    const stats = rangeStats(
      summary([
        { functionId: "mail", count: 10, errors: 5 },
        { functionId: "orders", count: 190, errors: 1 },
      ]),
      [],
      [],
    );
    expect(stats.total).toMatchObject({ count: 200, errors: 6, successPercent: 97 });
    expect(stats.functions.map((row) => [row.functionId, row.successPercent])).toEqual([
      ["orders", 99.5],
      ["mail", 50],
    ]);
    expect(stats.percentilesLastDaysOnly).toBe(false);
  });

  it("WorkspaceFunctionsThatDidNotRun_ListedWithZeroRuns_NoLatencyOrRate", () => {
    const stats = rangeStats(summary([{ functionId: "orders", count: 3, errors: 0 }]), [], ["orders", "idle"]);
    expect(stats.functions.at(-1)).toEqual({ functionId: "idle", count: 0, errors: 0, avgMs: null, p50Ms: null, p95Ms: null, successPercent: null });
  });

  it("FunctionsNotInTheWorkspace_StillListed_WhenTheyRan", () => {
    // A function deleted from the draft but still live keeps serving calls; its runs must show.
    const stats = rangeStats(summary([{ functionId: "old-live", count: 4, errors: 0 }]), [], ["new-draft"]);
    expect(stats.functions.map((row) => row.functionId)).toEqual(["old-live", "new-draft"]);
  });

  it("ThirtyDays_AddsOlderDays_LatencyOnlyFromLast7Days", () => {
    const stats = rangeStats(summary([{ functionId: "orders", count: 10, errors: 0 }]), [daily("2026-11-20", "orders", 90, 9), daily("2026-11-21", "mail", 5, 0)], []);
    expect(stats.total).toMatchObject({ count: 105, errors: 9, p95Ms: 50 });
    expect(stats.functions.find((row) => row.functionId === "orders")).toMatchObject({ count: 100, errors: 9, p95Ms: 50 });
    // mail ran only on the older days: no latency histogram for it.
    expect(stats.functions.find((row) => row.functionId === "mail")).toMatchObject({ count: 5, p95Ms: null, avgMs: 20 });
    expect(stats.percentilesLastDaysOnly).toBe(true);
  });

  it("NoRuns_DashesNotZeroPercent", () => {
    expect(rangeStats(summary([]), [], []).total).toMatchObject({ count: 0, successPercent: null, p50Ms: null, p95Ms: null, avgMs: null });
  });
});

describe("dayRows", () => {
  it("TodayAndYesterday_FromMinuteStats_OlderDaysFromDailySummary_EveryDayPresent", () => {
    // The daily summary adds a day only after 00:30 UTC of the next day: today must come from the minute stats.
    const rows = dayRows(
      [daily(FIRST_DAY, "orders", 7, 1), daily(DETAIL_FIRST_DAY, "orders", 999, 0)],
      [minute("2026-12-11T09:00:00Z", 4, 1), minute("2026-12-11T10:00:00Z", 2), minute("2026-12-10T23:59:00Z", 3)],
      43200,
      NOW,
    );
    expect(rows).toHaveLength(30);
    expect(rows[0]).toEqual({ day: FIRST_DAY, calls: 7, errors: 1 });
    expect(rows.at(-1)).toEqual({ day: "2026-12-11", calls: 6, errors: 1 });
    expect(rows.at(-2)).toEqual({ day: "2026-12-10", calls: 3, errors: 0 });
    // A day the minute stats cover is not counted twice from the daily summary.
    expect(rows.find((row) => row.day === DETAIL_FIRST_DAY)).toEqual({ day: DETAIL_FIRST_DAY, calls: 0, errors: 0 });
  });
});

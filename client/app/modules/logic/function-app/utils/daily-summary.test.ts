import { describe, expect, it } from "vitest";
import type { IMinutePoint, IRunDailyPoint } from "@/modules/logic/function-app/types/function-app.types";
import { dailyRows, lastDays, recentDayRows, recentWindow } from "@/modules/logic/function-app/utils/daily-summary";

const DAY = "2026-12-09";
const PREVIOUS_DAY = "2026-12-10";

const point = (functionId: string, day: string, patch: Partial<IRunDailyPoint> = {}): IRunDailyPoint => ({
  day,
  functionId,
  calls: 10,
  errors: 0,
  avgMs: 10,
  p95Ms: 50,
  topErrors: [],
  triggers: { http: 10 },
  ...patch,
});

describe("daily summary rows", () => {
  it("adds up the functions of a day with the average weighted by calls; no p95 across functions", () => {
    const rows = dailyRows(
      [
        point("orders", DAY, { calls: 30, errors: 2, avgMs: 20, topErrors: [{ code: "FN_TIMEOUT", count: 2 }] }),
        point("notify", DAY, { calls: 10, errors: 3, avgMs: 60, topErrors: [{ code: "FN_DB", count: 3 }] }),
        point("orders", PREVIOUS_DAY),
      ],
      false,
    );
    expect(rows.map((row) => row.day)).toEqual([PREVIOUS_DAY, DAY]);
    expect(rows[1]).toEqual({ day: DAY, calls: 40, errors: 5, avgMs: 30, p95Ms: null, topError: "FN_DB" });
  });

  it("shows the p95 of one function", () => {
    expect(dailyRows([point("orders", DAY, { p95Ms: 77 })], true)[0]?.p95Ms).toBe(77);
  });

  it("the last N UTC days end today", () => {
    expect(lastDays(Date.parse("2026-12-11T23:30:00Z"), 30)).toEqual({ from: "2026-11-12", to: "2026-12-11" });
  });
});

describe("days the summary does not have yet", () => {
  const minute = (at: string, count: number, p95Ms = 20): IMinutePoint =>
    ({ minute: at, count, errors: 1, coldStarts: 0, avgMs: 10, maxMs: 10, p50Ms: 10, p95Ms, bytesIn: 0, bytesOut: 0, logsDropped: 0 }) as IMinutePoint;

  it("reads from 00:00 UTC yesterday", () => {
    expect(recentWindow(Date.parse("2026-12-11T00:20:10Z"))).toEqual({ from: "2026-12-10T00:00:00.000Z", to: "2026-12-11T00:21:00.000Z" });
  });

  it("adds a row per missing day from the minute stats, and none for a day the summary already has", () => {
    const rows = recentDayRows([minute("2026-12-11T09:00:00Z", 3), minute("2026-12-11T10:00:00Z", 1, 90), minute("2026-12-10T09:00:00Z", 8)], new Set([PREVIOUS_DAY]), true);
    expect(rows).toEqual([{ day: "2026-12-11", calls: 4, errors: 2, avgMs: 10, p95Ms: 90, topError: null, live: true }]);
  });
});

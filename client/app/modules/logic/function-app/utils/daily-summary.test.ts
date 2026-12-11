import { describe, expect, it } from "vitest";
import type { IRunDailyPoint } from "@/modules/logic/function-app/types/function-app.types";
import { dailyRows, lastDays } from "@/modules/logic/function-app/utils/daily-summary";

const DAY = "2026-12-09";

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
        point("orders", "2026-12-10"),
      ],
      false,
    );
    expect(rows.map((row) => row.day)).toEqual(["2026-12-10", DAY]);
    expect(rows[1]).toEqual({ day: DAY, calls: 40, errors: 5, avgMs: 30, p95Ms: null, topError: "FN_DB" });
  });

  it("shows the p95 of one function", () => {
    expect(dailyRows([point("orders", DAY, { p95Ms: 77 })], true)[0]?.p95Ms).toBe(77);
  });

  it("the last N UTC days end today", () => {
    expect(lastDays(Date.parse("2026-12-11T23:30:00Z"), 30)).toEqual({ from: "2026-11-12", to: "2026-12-11" });
  });
});

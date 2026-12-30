import { describe, expect, it } from "vitest";
import type { IMinutePoint, IPodEvent, IPodStatPoint } from "@/modules/logic/function-app/types/function-app.types";
import { parseRange, podKey, podNames, podSeries, readySeries, refreshMsFor, stepMinutesFor, timeline, trafficRows, uptimeCells, uptimeOf } from "@/modules/logic/function-app/utils/dashboard";

const MINUTE_11 = "2026-12-02T11:00:00Z";
const NOW = Date.parse("2026-12-02T12:00:00Z");

describe("uptimeOf", () => {
  it("picks the biggest fitting unit", () => {
    expect(uptimeOf("2026-12-02T11:30:00Z", NOW)).toEqual({ unit: "minutes", count: 30 });
    expect(uptimeOf("2026-12-02T06:00:00Z", NOW)).toEqual({ unit: "hours", count: 6 });
    expect(uptimeOf("2026-11-29T12:00:00Z", NOW)).toEqual({ unit: "days", count: 3 });
  });

  it("nothing running, or an unreadable time, has no uptime", () => {
    expect(uptimeOf(null, NOW)).toBeNull();
    expect(uptimeOf("not a date", NOW)).toBeNull();
  });
});

const pod = (patch: Partial<IPodStatPoint>): IPodStatPoint => ({ minute: MINUTE_11, pod: "a", cpuMillis: 10, memoryMi: 100, ready: 1, restarts: 0, ...patch });
const stat = (patch: Partial<IMinutePoint>): IMinutePoint => ({
  minute: "2026-12-02T11:59:00Z",
  count: 10,
  errors: 1,
  coldStarts: 0,
  avgMs: 10,
  maxMs: 50,
  p50Ms: 10,
  p95Ms: 40,
  bytesIn: 0,
  bytesOut: 0,
  logsDropped: 0,
  ...patch,
});

describe("range", () => {
  it("an unknown or missing range is 1 h", () => {
    expect(parseRange(null).minutes).toBe(60);
    expect(parseRange("9y").id).toBe("1h");
    expect(parseRange("7d").minutes).toBe(10080);
    expect(parseRange("30d").minutes).toBe(43200);
  });

  it("long ranges refresh slower and have bigger steps", () => {
    expect(refreshMsFor(60)).toBe(30_000);
    expect(refreshMsFor(360)).toBe(30_000);
    expect(refreshMsFor(1440)).toBeGreaterThan(30_000);
    expect(refreshMsFor(10080)).toBeGreaterThan(refreshMsFor(1440));
    expect(stepMinutesFor(60)).toBe(1);
    expect(stepMinutesFor(10080)).toBe(84);
  });
});

describe("podSeries", () => {
  it("one column per pod, in the order of the sorted names; missing metric is null", () => {
    const points = [pod({ pod: "b", cpuMillis: 20 }), pod({ pod: "a", cpuMillis: null }), pod({ minute: "2026-12-02T11:01:00Z", pod: "a", cpuMillis: 12.34 })];
    const pods = podNames(points);
    expect(pods).toEqual(["a", "b"]);
    expect(podSeries(points, "cpuMillis", pods)).toEqual([
      { minute: MINUTE_11, p0: null, p1: 20 },
      { minute: "2026-12-02T11:01:00Z", p0: 12.3 },
    ]);
    expect(podKey(1)).toBe("p1");
  });

  it("no points give no rows", () => {
    expect(podSeries([], "memoryMi", [])).toEqual([]);
    expect(readySeries([])).toEqual([]);
  });

  it("adds ready pods and restarts of all pods per minute", () => {
    const rows = readySeries([pod({ pod: "a", ready: 1, restarts: 1 }), pod({ pod: "b", ready: 0.5, restarts: 2 })]);
    expect(rows).toEqual([{ minute: MINUTE_11, ready: 1.5, restarts: 3 }]);
  });
});

describe("trafficRows", () => {
  const now = Date.parse("2026-12-02T12:00:00Z");

  it("fills quiet minutes with zero calls", () => {
    const rows = trafficRows([stat({})], 5, 1, now);
    expect(rows).toHaveLength(6);
    expect(rows[0]).toMatchObject({ perMinute: 0, errorPercent: null });
    expect(rows.at(-2)).toMatchObject({ minute: "2026-12-02T11:59:00.000Z", perMinute: 10, p95Ms: 40, errorPercent: 10 });
  });

  it("groups steps: average calls, weighted p50, worst p95", () => {
    const rows = trafficRows([stat({ minute: "2026-12-02T11:50:00Z", count: 10, p50Ms: 10, p95Ms: 30 }), stat({ minute: "2026-12-02T11:52:00Z", count: 30, p50Ms: 20, p95Ms: 90, errors: 0 })], 30, 10, now);
    const row = rows.find((item) => item.perMinute > 0);
    expect(row).toMatchObject({ perMinute: 4, p50Ms: 18, p95Ms: 90, errorPercent: 2.5 });
  });

  it("no points give no rows", () => {
    expect(trafficRows([], 60, 1, now)).toEqual([]);
  });
});

describe("uptimeCells", () => {
  it("maps each bucket to up, down, partial or none (sleeping)", () => {
    const cells = uptimeCells([
      { minute: "a", upPercent: 100, state: "up" },
      { minute: "b", upPercent: 0, state: "down" },
      { minute: "c", upPercent: 40, state: "partial" },
      { minute: "d", upPercent: null, state: "sleeping" },
    ]);
    expect(cells.map((cell) => cell.state)).toEqual(["up", "down", "partial", "none"]);
    expect(cells[2].percent).toBe(40);
  });
});

describe("timeline", () => {
  const event = (id: string, kind: string, normal?: boolean): IPodEvent => ({ id, kind, pod: "p", reason: "Unhealthy", message: "m", count: 1, at: `2026-12-10T10:00:0${id}Z`, ...(normal ? { normal } : {}) });

  it("a health check failing during start or sleep is muted, not a warning", () => {
    const [muted] = timeline([event("1", "probe-failed", true)], []);
    expect(muted).toMatchObject({ warn: false, muted: true });
  });

  it("a real problem warns; scaling is neither", () => {
    const rows = timeline([event("1", "probe-failed"), event("2", "oom-killed"), event("3", "scale-up")], []);
    expect(rows.map((row) => [row.warn, row.muted ?? false])).toEqual([
      [false, false],
      [true, false],
      [true, false],
    ]);
  });
});

import { describe, expect, it } from "vitest";
import {
  formatDuration,
  formatRelativeTime,
  formatRunCount,
  formatTimeOfDay,
} from "@/modules/logic/functions/utils/format";

const NOW = new Date("2026-09-10T12:00:00.000Z").getTime();
const ago = (ms: number) => new Date(NOW - ms).toISOString();

describe("formatRelativeTime", () => {
  it("reads as the design's relative times", () => {
    expect(formatRelativeTime(ago(20_000), NOW)).toBe("just now");
    expect(formatRelativeTime(ago(3 * 60_000), NOW)).toBe("3 min ago");
    expect(formatRelativeTime(ago(60 * 60_000), NOW)).toBe("1 hour ago");
    expect(formatRelativeTime(ago(5 * 60 * 60_000), NOW)).toBe("5 hours ago");
    expect(formatRelativeTime(ago(24 * 60 * 60_000), NOW)).toBe("yesterday");
    expect(formatRelativeTime(ago(4 * 24 * 60 * 60_000), NOW)).toBe("4 days ago");
  });

  it("has an em dash for a function that has never run", () => {
    expect(formatRelativeTime(null, NOW)).toBe("—");
  });

  it("passes an unparseable value straight through rather than showing NaN", () => {
    expect(formatRelativeTime("not-a-date", NOW)).toBe("not-a-date");
  });
});

describe("formatDuration", () => {
  it("switches unit with magnitude", () => {
    expect(formatDuration(684)).toBe("684 ms");
    expect(formatDuration(2_040)).toBe("2.04 s");
    expect(formatDuration(75_000)).toBe("1 min 15 s");
    expect(formatDuration(null)).toBe("—");
  });

  it("reads the two decimals as hundredths of a second", () => {
    // 7.99 s is 7990 ms, not 7 s 99 ms — the question the runs page invites.
    expect(formatDuration(7_990)).toBe("7.99 s");
    expect(formatDuration(7_930)).toBe("7.93 s");
    expect(formatDuration(1_000)).toBe("1.00 s");
  });

  it("carries a rounded-up remainder instead of printing an impossible time", () => {
    // Rounding each half on its own gave "60.00 s" and "1 min 60 s".
    expect(formatDuration(59_999)).toBe("1 min 0 s");
    expect(formatDuration(119_600)).toBe("2 min 0 s");
    expect(formatDuration(60_000)).toBe("1 min 0 s");
    expect(formatDuration(123_000)).toBe("2 min 3 s");
  });

  it("holds the boundary either side of a minute", () => {
    expect(formatDuration(59_000)).toBe("59.00 s");
    expect(formatDuration(59_994)).toBe("59.99 s");
  });
});

describe("formatRunCount", () => {
  it("groups thousands, as the list does", () => {
    expect(formatRunCount(1204)).toBe("1,204");
    expect(formatRunCount(0)).toBe("0");
  });
});

describe("formatTimeOfDay", () => {
  it("keeps milliseconds, which log lines and the stage timeline need", () => {
    expect(formatTimeOfDay("2026-09-10T12:00:00.118Z")).toMatch(/\.118$/);
  });
});

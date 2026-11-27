import { describe, expect, it } from "vitest";

import {
  formatBucketLabel,
  formatCalendarDate,
  formatDateTimeWithSeconds,
  formatDayLabel,
  formatRelativeTime,
  showSeriesMarkers,
} from "@/modules/data/data-gateway/pages/graph-analytics/graph-log-formatters";

describe("formatBucketLabel", () => {
  it("reads a day bucket as a calendar date, without shifting it into local time", () => {
    // A UTC midnight converted to a local instant would land on 30 Aug west of UTC.
    expect(formatBucketLabel("2026-08-31T00:00:00Z", "daily")).toBe("31 Aug");
    expect(formatDayLabel("2026-08-31T00:00:00Z")).toBe("31 Aug");
  });

  it("reads an hourly bucket as an instant, so it shows the viewer's own clock", () => {
    const label = formatBucketLabel("2026-08-31T09:00:00Z", "hourly");
    expect(label).toMatch(/^\d{1,2} Aug \d{2}:\d{2}$/);
  });
});

describe("showSeriesMarkers", () => {
  it("marks sparse series, which a line alone would leave blank", () => {
    // The bug this exists for: a week-long range where only one day saw traffic.
    expect(showSeriesMarkers(1)).toBe(true);
    expect(showSeriesMarkers(8)).toBe(true);
  });

  it("drops markers once they would read as noise", () => {
    expect(showSeriesMarkers(192)).toBe(false);
  });
});

describe("formatters in a non-English UI language (issue 31)", () => {
  it("keeps the English patterns", () => {
    expect(formatCalendarDate(new Date(2026, 7, 24), "en")).toBe("24 Aug 2026");
    expect(formatDateTimeWithSeconds("2026-08-31T09:05:07Z", "en")).toBe("31 Aug 2026, 09:05:07");
    expect(formatRelativeTime("not a date", "en")).toBe("—");
  });

  it("uses the language's Intl format, and keeps a day bucket on its calendar date (H6)", () => {
    expect(formatDayLabel("2026-08-31T00:00:00Z", "de")).toBe(
      new Intl.DateTimeFormat("de", { day: "numeric", month: "short" }).format(new Date(2026, 7, 31)),
    );
    expect(formatCalendarDate(new Date(2026, 7, 24), "fr")).toBe(
      new Intl.DateTimeFormat("fr", { day: "numeric", month: "short", year: "numeric" }).format(new Date(2026, 7, 24)),
    );
    expect(formatDateTimeWithSeconds("2026-08-31T09:05:07Z", "de")).toBe(
      new Intl.DateTimeFormat("de", {
        day: "numeric",
        month: "short",
        year: "numeric",
        hour: "2-digit",
        minute: "2-digit",
        second: "2-digit",
        hourCycle: "h23",
      }).format(new Date("2026-08-31T09:05:07Z")),
    );
    expect(formatRelativeTime(new Date(Date.now() - 2 * 86400 * 1000).toISOString(), "de")).toBe(
      new Intl.RelativeTimeFormat("de", { numeric: "auto" }).format(-2, "day"),
    );
  });

  it("keeps the placeholder for invalid values in every language (C3)", () => {
    expect(formatDateTimeWithSeconds("nope", "de")).toBe("—");
    expect(formatBucketLabel("nope", "hourly", "de")).toBe("—");
    expect(formatDayLabel("nope", "de")).toBe("—");
  });
});

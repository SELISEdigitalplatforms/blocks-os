import { describe, expect, it } from "vitest";
import { uptimeOf } from "@/modules/logic/function-app/utils/dashboard";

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

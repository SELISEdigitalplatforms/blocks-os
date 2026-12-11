import { describe, expect, it } from "vitest";
import { serviceLinesOf } from "@/modules/logic/function-app/utils/app-log";

describe("serviceLinesOf", () => {
  it("ServiceAuditOnly_FailedDeploysWarn_OsEntriesLeftOut", () => {
    const lines = serviceLinesOf(
      [],
      [
        { id: "a1", type: "deploy.failed", at: "2026-12-10T10:00:00Z", actor: null, deployId: "d1", source: "service", details: {} },
        { id: "a2", type: "tenant.paused", at: "2026-12-10T10:01:00Z", actor: "u1", deployId: null, source: "service", details: {} },
        { id: "a3", type: "settings.changed", at: "2026-12-10T10:02:00Z", actor: "u1", deployId: null, source: "os", details: {} },
      ],
      "2026-12-10T09:00:00Z",
    );
    expect(lines.map((line) => [line.kind, line.level, line.message])).toEqual([
      ["app", "warn", "deploy failed"],
      ["app", "info", "tenant paused (a team member)"],
    ]);
  });

  it("RuntimeStart_ShowsPlainNameAndInstanceLabel_NeverThePlatformName", () => {
    const [line] = serviceLinesOf(
      [],
      [{ id: "a4", type: "runtime.bootstrap", at: "2026-12-10T10:03:00Z", actor: null, deployId: null, source: "service", details: { instance: "i-0a1b2c3d4e" } }],
      "2026-12-10T09:00:00Z",
    );
    expect(line?.message).toMatch(/^runtime started \(Instance \d+\)$/);
  });
});

import { describe, expect, it, vi } from "vitest";

vi.mock("@/lib/http-client", () => ({ api: { logic: {} }, getRuntimeEnv: () => "" }));
vi.mock("@seliseblocks/genesis-os", () => ({ tStatic: (_module: string, key: string) => key, useProjectStore: { getState: () => ({}) } }));

import { mergeAudit } from "@/modules/logic/function-app/services/function-app.service";
import type { IAuditEvent } from "@/modules/logic/function-app/types/function-app.types";

const osEntry = (id: string, at: string): IAuditEvent => ({ id, type: "settings.changed", at, actor: "u1", deployId: null, source: "os", details: {} });

describe("mergeAudit", () => {
  it("BothOwners_NewestFirst_CutToThePageSize", () => {
    const page = mergeAudit(
      { status: "fulfilled", value: { items: [osEntry("o1", "2026-12-06T10:00:00Z")], totalCount: 1 } },
      { status: "fulfilled", value: { items: [{ eventId: "s1", type: "deploy.succeeded", at: "2026-12-06T11:00:00Z", details: { ok: true } }, { eventId: "s0", type: "tenant.paused", at: "2026-12-06T09:00:00Z", details: {} }], total: 2 } },
      2,
    );

    expect(page.items.map((item) => item.id)).toEqual(["s1", "o1"]);
    expect(page.items[0]).toMatchObject({ source: "service", actor: null, details: { ok: "true" } });
    expect(page.totalCount).toBe(3);
  });

  it("OneOwnerThatCannotAnswer_IsLeftOut_AndBothFailingIsAnError", () => {
    const failed = { status: "rejected" as const, reason: new Error("down") };

    expect(mergeAudit({ status: "fulfilled", value: { items: [osEntry("o1", "2026-12-06T10:00:00Z")], totalCount: 1 } }, failed, 8).items).toHaveLength(1);
    expect(() => mergeAudit(failed, failed, 8)).toThrow("down");
  });
});

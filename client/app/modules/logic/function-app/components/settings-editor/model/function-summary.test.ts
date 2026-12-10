import { describe, expect, it } from "vitest";
import { statusOf, triggerLines, whoCanCall } from "@/modules/logic/function-app/components/settings-editor/model/function-summary";

describe("triggerLines", () => {
  it("WebRoute_ShowsMethodsAndPath", () => {
    const lines = triggerLines("create-order", { routes: [{ method: "GET", path: "/orders" }, { method: "POST", path: "/orders" }] });

    expect(lines).toEqual([{ kind: "web", text: "GET, POST /orders" }]);
  });

  it("NoRoute_IsCalledByItsId", () => {
    expect(triggerLines("ping", {})).toEqual([{ kind: "web", text: "POST /ping" }]);
  });

  it("ScheduleAndAction_ShowOneLineEach_WebOffIsLeftOut", () => {
    const lines = triggerLines("nightly", {
      triggers: ["schedule", "action"],
      schedules: [{ cron: "0 2 * * *" }],
      actions: ["user.created", "user.deleted"],
    });

    expect(lines.map((line) => line.text)).toEqual(["Schedule 0 2 * * *", "Action user.created", "Action user.deleted"]);
  });
});

describe("whoCanCall", () => {
  it("PublicSignedInAndPermission", () => {
    expect(whoCanCall({ visibility: "public" })).toEqual({ mode: "public" });
    expect(whoCanCall({ visibility: "private" })).toEqual({ mode: "signed-in" });
    expect(whoCanCall({ access: { resource: "fn::orders::call" } })).toEqual({ mode: "permission", resource: "fn::orders::call" });
  });
});

describe("statusOf", () => {
  it("PausedWins_ThenNotSet_ThenReady", () => {
    expect(statusOf(true, 3)).toEqual({ kind: "paused" });
    expect(statusOf(false, 2)).toEqual({ kind: "not-set", count: 2 });
    expect(statusOf(false, 0)).toEqual({ kind: "ready" });
  });
});

import { describe, expect, it } from "vitest";
import { codeReads, functionReads, importersOf, packagesOf } from "@/modules/logic/function-app/components/settings-editor/model/code-reads";
import {
  clearSchedules,
  removeSchedule,
  routeProblemOf,
  setMiddlewareUse,
  setWebRoute,
  toggleTrigger,
} from "@/modules/logic/function-app/components/settings-editor/model/function-settings";
import {
  mergeShown,
  middlewareOps,
  moveToPhase,
  reorderPhase,
} from "@/modules/logic/function-app/components/settings-editor/model/middleware-order";
import type { FunctionTrigger, IMiddlewareEntry } from "@/modules/logic/function-app/types/settings.types";
import { serveRules } from "@/modules/logic/function-app/test-utils/fn-rules";

const AUTH = ".blocks/middleware/auth.json";
const LOG = ".blocks/middleware/log.json";
const AUTH_FILE = "middleware/auth.ts";
const CREATE_ORDER = "functions/orders/create-order.ts";

const entries: IMiddlewareEntry[] = [
  { name: "auth", order: 1, phases: ["before"] },
  { name: "log", order: 2, phases: ["before", "error"] },
  { name: "report", order: 3, phases: ["error"] },
  { name: "plan", order: 4, phases: ["before"] },
];

const parsed = (content: string | undefined) => JSON.parse(content ?? "{}");

describe("middleware order changes", () => {
  it("Reorder_WritesEveryChangedFile_InOneBatch_WithTheNewSequence", () => {
    const ops = middlewareOps(reorderPhase(entries, "before", ["plan", "auth", "log"]), new Map());
    const orders = Object.fromEntries(ops.map((op) => [op.path, parsed(op.content).order]));
    expect(ops.every((op) => op.op === "put")).toBe(true);
    expect(orders[".blocks/middleware/plan.json"]).toBeLessThan(orders[AUTH]);
    expect(orders[AUTH]).toBeLessThan(orders[LOG]);
  });

  it("Reorder_KeepsMiddlewareOfOtherPhasesInTheirPlace", () => {
    const changes = reorderPhase(entries, "before", ["plan", "auth", "log"]);
    const order = (name: string) => changes.get(name)?.order ?? entries.find((entry) => entry.name === name)?.order ?? 0;
    // `report` (error only) stays between the before-slots it sat between: after the 2nd and before the 3rd.
    expect(order("auth")).toBeLessThan(order("report"));
    expect(order("report")).toBeLessThan(order("log"));
  });

  it("Reorder_WithANameMissing_ChangesNothing", () => {
    expect(reorderPhase(entries, "before", ["plan", "auth"]).size).toBe(0);
  });

  it("FunctionList_Reorder_LeavesHiddenMiddlewareWhereTheyAre", () => {
    expect(mergeShown(["auth", "log", "plan"], ["plan", "auth"])).toEqual(["plan", "log", "auth"]);
  });

  it("MoveToPhase_LeavesTheOldPhase_AndKeepsTheOthers", () => {
    expect(moveToPhase(entries[1], "before", "after").get("log")?.phases).toEqual(["error", "after"]);
  });

  it("LegacyMatchKeys_AreNeverWrittenBack", () => {
    const old = JSON.stringify({ order: 1, phases: ["before"], match: { routes: ["/a"], roles: { any: ["x"] }, tags: { any: ["orders"] } }, triggers: ["http"] });
    const [op] = middlewareOps(reorderPhase(entries, "before", ["log", "auth", "plan"]), new Map([[AUTH, old]])).filter((item) => item.path === AUTH);
    const written = parsed(op.content);
    expect(written.match).toEqual({ tags: { any: ["orders"] } });
    expect(Object.keys(written).sort((a, b) => a.localeCompare(b))).toEqual(["match", "order", "phases"]);
  });
});

describe("function settings", () => {
  it("UseForThisFunction_Off_AddsToSkip_On_RemovesIt", () => {
    expect(setMiddlewareUse({ skipMiddleware: ["log"] }, "auth", false).skipMiddleware).toEqual(["log", "auth"]);
    expect(setMiddlewareUse({ skipMiddleware: ["log", "auth"] }, "auth", true).skipMiddleware).toEqual(["log"]);
  });

  it("WebRoute_OneRoutePerMethod_SamePath_DefaultsToPost", () => {
    expect(setWebRoute("orders", ["PUT", "GET"]).routes).toEqual([
      { method: "GET", path: "/orders" },
      { method: "PUT", path: "/orders" },
    ]);
    expect(setWebRoute("/orders", []).routes).toEqual([{ method: "POST", path: "/orders" }]);
    expect(setWebRoute("  ", ["GET"]).routes).toEqual([]);
  });

  it("RouteProblem_OptionalParam_OnlyAtTheEnd_NotWithWildcard", () => {
    expect(routeProblemOf("/start/:id?")).toBeNull();
    expect(routeProblemOf("/a/:b?/:c?")).toBeNull();
    expect(routeProblemOf("/a/:b/*")).toBeNull();
    expect(routeProblemOf("/a/:b?/c")).toBe("SETTINGS_TAB.ROUTE_OPTIONAL_END");
    expect(routeProblemOf("/a/:b?/*")).toBe("SETTINGS_TAB.ROUTE_OPTIONAL_WILDCARD");
    expect(routeProblemOf("/a/*/:b?")).toBe("SETTINGS_TAB.ROUTE_WILDCARD_LAST");
    expect(routeProblemOf("/a/:?")).toBe("SETTINGS_TAB.ROUTE_BAD_PARAM");
    expect(routeProblemOf("/:id?")).toBe("SETTINGS_TAB.ROUTE_OPTIONAL_ALONE");
  });

  it("RouteProblem_UsesTheServicesPatternsAndReservedNames", () => {
    expect(routeProblemOf("/orders/:id/:id")).toBe("SETTINGS_TAB.ROUTE_PARAM_TWICE");
    expect(routeProblemOf("/orders/a b")).toBe("SETTINGS_TAB.ROUTE_BAD_CHARS");
    expect(routeProblemOf("/manage/x")).toBe("SETTINGS_TAB.ROUTE_RESERVED");
    const restore = serveRules((rules) => ({ ...rules, reservedNames: ["admin"] }));
    expect(routeProblemOf("/manage/x")).toBeNull();
    expect(routeProblemOf("/admin")).toBe("SETTINGS_TAB.ROUTE_RESERVED");
    restore();
  });

  it("ScheduleOn_AddsAFirstSchedule_RemovingTheLast_TurnsItOff", () => {
    expect(toggleTrigger({ triggers: ["http"] }, "schedule", true)).toEqual({ triggers: ["http", "schedule"], schedules: [{ cron: "0 2 * * *" }] });
    expect(removeSchedule({ triggers: ["http", "schedule"], schedules: [{ cron: "0 2 * * *" }] }, 0)).toEqual({ schedules: [], triggers: ["http"] });
  });

  it("ScheduleOff_RemovesTheSavedSchedules_NoOtherTriggerTouchesThem", () => {
    const settings = { triggers: ["http", "schedule"] as FunctionTrigger[], schedules: [{ cron: "0 2 * * *" }] };
    expect(toggleTrigger(settings, "schedule", false)).toEqual({ triggers: ["http"], schedules: [] });
    expect(clearSchedules({ triggers: ["http"], schedules: [{ cron: "0 2 * * *" }] })).toEqual({ triggers: ["http"], schedules: [] });
    expect(toggleTrigger(settings, "http", false)).toEqual({ triggers: ["schedule"] });
  });

});

describe("code reads", () => {
  const files = new Map([
    [CREATE_ORDER, 'import { priceOf } from "@lib/pricing";\nimport x from "zod";\nconst db = ctx.config.DB_NAME;\nawait ctx.secrets.get("MONGO_URL");'],
    ["lib/pricing.ts", 'import { rates } from "./payments/stripe";\nconst vat = ctx.config["VAT_RATE"];'],
    ["lib/payments/stripe.ts", 'import { priceOf } from "../pricing";\nconst key = await ctx.secrets.get("PAYMENT_API_KEY");'],
    ["functions/other.ts", 'const a = ctx.config.UNRELATED;'],
  ]);

  it("ConfigNames_FollowLibImports_ThroughCycles", () => {
    expect(codeReads(CREATE_ORDER, files)).toEqual({
      config: ["DB_NAME", "VAT_RATE"],
      secrets: ["MONGO_URL", "PAYMENT_API_KEY"],
    });
  });

  it("InitAndMiddleware_AreRead_WithTheFileThatReadsEachName", () => {
    const withShared = new Map(files);
    withShared.set("init.ts", 'import { open } from "@lib/db";\nctx.config.INIT_FLAG;');
    withShared.set("lib/db.ts", 'ctx.secrets.get("DB_PASSWORD_SECRET");');
    withShared.set(AUTH_FILE, 'ctx.config.AUTH_ISSUER;\nctx.config.DB_NAME;\nctx.secrets.get("MONGO_URL");');
    expect(functionReads(CREATE_ORDER, ["init.ts", AUTH_FILE], withShared)).toEqual({
      config: [{ name: "AUTH_ISSUER", from: AUTH_FILE }, { name: "DB_NAME" }, { name: "INIT_FLAG", from: "init.ts" }, { name: "VAT_RATE" }],
      secrets: [{ name: "DB_PASSWORD_SECRET", from: "init.ts" }, { name: "MONGO_URL" }, { name: "PAYMENT_API_KEY" }],
    });
  });

  it("MissingInitFile_AddsNothing", () => {
    expect(functionReads(CREATE_ORDER, ["init.ts"], files).config.map((read) => read.name)).toEqual(["DB_NAME", "VAT_RATE"]);
  });

  it("LibFile_ListsTheFilesThatImportIt_WithTheLine", () => {
    expect(importersOf("lib/pricing.ts", files)).toEqual([
      { path: CREATE_ORDER, line: 1 },
      { path: "lib/payments/stripe.ts", line: 1 },
    ]);
  });
});

const A_FILE = "functions/a.ts";
const ZOD_IMPORT = 'import { z } from "zod";';

describe("packagesOf", () => {
  it("OwnImportsAndThoseOfTheLibFilesItReaches_NoNodeBuiltinsNoLibAlias", () => {
    const files = new Map([
      [A_FILE, `${ZOD_IMPORT}\nimport { util } from "@lib/util";\nimport fs from "node:fs";`],
      ["lib/util.ts", 'import dayjs from "dayjs";'],
      ["functions/b.ts", 'import pg from "pg";'],
    ]);

    expect(packagesOf([A_FILE], files)).toEqual(["dayjs", "zod"]);
    expect(packagesOf([A_FILE, "functions/b.ts"], files)).toEqual(["dayjs", "pg", "zod"]);
    expect(packagesOf(["functions/none.ts"], files)).toEqual([]);
  });
});

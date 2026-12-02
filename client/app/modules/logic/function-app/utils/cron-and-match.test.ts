import { describe, expect, it } from "vitest";
import { isValidCron, nextRuns, toCron, toSimple } from "@/modules/logic/function-app/utils/cron";
import { appliesTo, chainFor, noMatchReason } from "@/modules/logic/function-app/utils/middleware-match";
import type { IFunctionEntry, IMiddlewareEntry } from "@/modules/logic/function-app/types/settings.types";

const WEEKDAYS = "0 2 * * 1-5";
const CREATE_ORDER = "create-order";

describe("schedules", () => {
  it("reads weekdays at 02:00 as the daily form and writes it back unchanged", () => {
    const simple = toSimple(WEEKDAYS);
    expect(simple).toMatchObject({ mode: "daily", time: "02:00", days: [1, 2, 3, 4, 5] });
    expect(toCron(simple)).toBe(WEEKDAYS);
  });

  it("keeps a cron it cannot show in the simple form as plain cron", () => {
    expect(toSimple("15 */3 1 * *")).toMatchObject({ mode: "cron", cron: "15 */3 1 * *" });
  });

  it("lists the next weekday runs in UTC, skipping the weekend", () => {
    const friday = new Date("2026-12-04T03:00:00Z");
    expect(nextRuns(WEEKDAYS, friday, 2).map((run) => run.toISOString())).toEqual([
      "2026-12-07T02:00:00.000Z",
      "2026-12-08T02:00:00.000Z",
    ]);
  });

  it("refuses a cron with the wrong number of fields or out-of-range values", () => {
    expect(isValidCron("0 2 * *")).toBe(false);
    expect(isValidCron("61 2 * * *")).toBe(false);
  });
});

const fn = (patch: Partial<IFunctionEntry>): IFunctionEntry => ({
  id: CREATE_ORDER,
  name: CREATE_ORDER,
  visibility: "private",
  triggers: ["http"],
  routes: [{ method: "POST", path: "/orders" }],
  tags: ["orders"],
  skipMiddleware: [],
  ...patch,
});

const mw = (patch: Partial<IMiddlewareEntry>): IMiddlewareEntry => ({ name: "check-plan", order: 2, phases: ["before"], ...patch });

describe("middleware matching (same rules as the tenant app)", () => {
  it("exclude beats include", () => {
    const entry = mw({ match: { functions: { include: [CREATE_ORDER], exclude: [CREATE_ORDER] } } });
    expect(noMatchReason(entry, fn({}))).toBe("excluded");
  });

  it("tags any/none decide per function", () => {
    const entry = mw({ match: { tags: { any: ["orders", "billing"], none: ["internal"] } } });
    expect(noMatchReason(entry, fn({}))).toBeNull();
    expect(noMatchReason(entry, fn({ tags: ["orders", "internal"] }))).toBe("tags");
  });

  it("an after middleware never runs for an action-only function", () => {
    expect(noMatchReason(mw({ phases: ["after"] }), fn({ triggers: ["action"] }))).toBe("phases");
  });

  it("an action function also matches a queue rule", () => {
    expect(noMatchReason(mw({ match: { triggers: ["queue"] } }), fn({ triggers: ["action"] }))).toBeNull();
  });

  it("a function's skip list turns one middleware off for it only", () => {
    const entry = mw({});
    expect(appliesTo(entry, [fn({ skipMiddleware: ["check-plan"] }), fn({ id: "get-order", name: "get-order" })])).toBe(1);
  });

  it("the chain runs before-middleware by order then name, and marks request-only rules as some calls", () => {
    const chain = chainFor(fn({}), [
      mw({ name: "b", order: 1 }),
      mw({ name: "a", order: 1, match: { methods: ["POST"] } }),
      mw({ name: "late", order: 0, phases: ["after", "error"] }),
    ]);
    expect(chain.before.map((item) => [item.entry.name, item.conditional])).toEqual([
      ["a", true],
      ["b", false],
    ]);
    expect(chain.after.map((item) => `${item.entry.name}:${item.phase}`)).toEqual(["late:after", "late:error"]);
  });

  it("environments are ignored without an environment and checked with one", () => {
    const entry = mw({ match: { environments: ["prod"] } });
    expect(noMatchReason(entry, fn({}))).toBeNull();
    expect(noMatchReason(entry, fn({}), "dev")).toBe("environment");
  });
});

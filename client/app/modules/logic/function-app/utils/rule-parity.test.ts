import { describe, expect, it } from "vitest";
import { FALLBACK_RULES } from "@/modules/logic/function-app/constants/fn-rules-fallback";
import type { IFnRules } from "@/modules/logic/function-app/types/fn-rules.types";
import { ruleMismatches } from "@/modules/logic/function-app/utils/rule-parity";

const ORDERS = { id: "create-order", name: "Create order", tags: ["orders", "write"] };

const withCases = (cases: IFnRules["cases"]): IFnRules => ({ ...FALLBACK_RULES, cases });

describe("ruleMismatches", () => {
  it("TheConsoleMatcherAndRouteCheck_AgreeWithCasesLikeTheServices", () => {
    const rules = withCases({
      middlewareMatch: [
        { name: "exclude beats include", middleware: { name: "log", match: { functions: { include: ["create-order"], exclude: ["Create order"] } } }, fn: ORDERS, runs: false },
        { name: "tags all", middleware: { name: "log", match: { tags: { all: ["orders", "write"] } } }, fn: ORDERS, runs: true },
        { name: "the function skips it", middleware: { name: "log" }, fn: { ...ORDERS, skipMiddleware: ["log"] }, runs: false },
      ],
      routePaths: [
        { path: "/orders/:id?", valid: true },
        { path: "/orders/:id?/items", valid: false },
        { path: "/manage/orders", valid: false },
        { path: "/orders/:id/:id", valid: false },
      ],
    });
    expect(ruleMismatches(rules)).toEqual([]);
  });

  it("ACaseTheConsoleAnswersDifferently_IsNamed", () => {
    const rules = withCases({
      middlewareMatch: [{ name: "new rule", middleware: { name: "log", match: { tags: { any: ["billing"] } } }, fn: ORDERS, runs: true }],
      routePaths: [{ path: "/orders/:id?/items", valid: true }],
    });
    expect(ruleMismatches(rules)).toEqual(["middleware: new rule", "route: /orders/:id?/items"]);
  });
});

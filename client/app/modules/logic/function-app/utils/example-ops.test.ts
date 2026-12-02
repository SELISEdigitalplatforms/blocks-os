import { describe, expect, it } from "vitest";
import { EXAMPLES, exampleById } from "@/modules/logic/function-app/constants/guide-examples";
import { exampleFacts, planExample, uniqueName } from "@/modules/logic/function-app/utils/example-ops";
import { missingImportsIn } from "@/modules/logic/function-app/utils/code-scan";

const ORDERS = "orders-api";
const ORDERS_FILE = "functions/orders-api.ts";

describe("planExample", () => {
  it("Function_WritesTheCodeAndItsSettingsFileInOneBatch", () => {
    const example = exampleById(ORDERS);
    expect(example).toBeDefined();
    const plan = planExample(example!, []);
    expect(plan.ops.map((op) => [op.op, op.path])).toEqual([
      ["put", ORDERS_FILE],
      ["put", ".blocks/functions/orders-api.json"],
    ]);
    expect(JSON.parse(plan.ops[1].content ?? "")).toMatchObject({ triggers: ["http"], visibility: "private" });
    expect(plan.codePath).toBe(ORDERS_FILE);
  });

  it("Middleware_WritesIntoMiddlewareFolders_WithOnlyFunctionsAndTagsMatching", () => {
    const plan = planExample(exampleById("require-sign-in")!, []);
    expect(plan.ops.map((op) => op.path)).toEqual(["middleware/require-sign-in.ts", ".blocks/middleware/require-sign-in.json"]);
    const settings = JSON.parse(plan.ops[1].content ?? "") as { match?: Record<string, unknown> };
    expect(Object.keys(settings.match ?? {})).toEqual(["tags"]);
  });

  it("NameAlreadyTaken_GetsTheNextFreeName_NeverOverwritesAFile", () => {
    const taken = [ORDERS_FILE, "functions/sub/orders-api-2.ts"];
    expect(planExample(exampleById(ORDERS)!, taken).id).toBe("orders-api-3");
    expect(uniqueName("a", new Set())).toBe("a");
  });

  it("EveryExample_HasValidSettings_AndImportsNothingThatNeedsAPackage", () => {
    EXAMPLES.forEach((example) => {
      const plan = planExample(example, []);
      expect(() => JSON.parse(plan.ops[1].content ?? "")).not.toThrow();
      expect(missingImportsIn(plan.codePath, example.code, {})).toEqual([]);
    });
    expect(EXAMPLES).toHaveLength(10);
  });
});

describe("exampleFacts", () => {
  it("ReadsRoutesCollectionsAndSecretsFromTheExample", () => {
    const orders = exampleFacts(exampleById(ORDERS)!);
    expect(orders.triggers).toEqual(["GET /orders", "POST /orders"]);
    expect(orders.collections).toEqual(["orders"]);
    expect(orders.packages).toEqual([]);
    const hook = exampleFacts(exampleById("stripe-webhook")!);
    expect(hook).toMatchObject({ visibility: "public", secrets: ["WEBHOOK_SECRET"] });
  });

  it("EveryExample_ThatReadsASecretOrConfig_SaysSo", () => {
    EXAMPLES.forEach((example) => {
      const facts = exampleFacts(example);
      expect(facts.secrets.map((name) => ({ kind: "secret", name }))).toEqual((example.needs ?? []).filter((need) => need.kind === "secret"));
    });
  });
});

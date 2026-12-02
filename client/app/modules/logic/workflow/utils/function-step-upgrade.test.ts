import { describe, expect, it } from "vitest";
import { upgradeNode } from "@/modules/logic/workflow/utils/node-upgraders";
import type { WorkflowNode } from "@/modules/logic/workflow/models/node.model";

const functionStep = (version: "v1" | "v2", parameters: Record<string, unknown>): WorkflowNode =>
  ({
    id: "f1",
    name: "Function",
    category: "action",
    type: "function",
    version,
    position: { x: 0, y: 0 },
    parameters,
    handle: { sources: [{ key: "source", label: "" }], targets: [{ key: "target", label: "" }] },
  }) as unknown as WorkflowNode;

describe("function step saved before v3", () => {
  it.each(["v1", "v2"] as const)("loads a %s step as v3, keeping its function and body and calling by id with POST", (version) => {
    const upgraded = upgradeNode(
      functionStep(version, { functionId: "orders", inputMode: "expression", inputExpression: "{}", waitTimeoutSec: 30 }),
    );

    expect(upgraded.version).toBe("v3");
    expect(upgraded.parameters).toMatchObject({
      functionId: "orders",
      inputMode: "expression",
      inputExpression: "{}",
      route: "",
      method: "POST",
      timeoutSeconds: 60,
    });
    expect(upgraded.parameters).not.toHaveProperty("waitTimeoutSec");
    expect(upgraded.handle?.sources[0].key).toBe("source");
  });

  it("leaves other v2 nodes at v2", () => {
    const ifNode = { ...functionStep("v2", {}), type: "if", category: "logic" } as unknown as WorkflowNode;
    expect(upgradeNode(ifNode).version).toBe("v2");
  });
});

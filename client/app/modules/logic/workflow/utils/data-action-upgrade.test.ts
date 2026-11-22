import { describe, expect, it } from "vitest";
import { hasLegacyDataActionKeys, stripDataActionLegacyKeys } from "@/modules/logic/workflow/utils/data-action-upgrade";
import { upgradeNode } from "@/modules/logic/workflow/utils/node-upgraders";
import type { WorkflowNode } from "@/modules/logic/workflow/models/node.model";

describe("stripDataActionLegacyKeys", () => {
  it("drops projectShortKey and apiBaseUrl from a Data Action node and keeps the rest", () => {
    const node = { type: "dataAction", parameters: { schemaName: "Task", projectShortKey: "slug", apiBaseUrl: "https://a" } };
    expect(hasLegacyDataActionKeys(node)).toBe(true);
    expect(stripDataActionLegacyKeys(node)).toEqual({ type: "dataAction", parameters: { schemaName: "Task" } });
    expect(node.parameters.projectShortKey).toBe("slug");
  });

  it("returns the same object for a clean Data Action node or another node type", () => {
    const clean = { type: "dataAction", parameters: { schemaName: "Task" } };
    const iam = { type: "iamUser", parameters: { apiBaseUrl: "https://iam" } };
    expect(stripDataActionLegacyKeys(clean)).toBe(clean);
    expect(stripDataActionLegacyKeys(iam)).toBe(iam);
    expect(stripDataActionLegacyKeys({ type: "dataAction", parameters: null })).toEqual({ type: "dataAction", parameters: null });
  });

  it("runs when a stored workflow is loaded (upgradeNode)", () => {
    const stored = {
      id: "d",
      name: "Data",
      category: "action",
      type: "dataAction",
      version: "v2",
      position: { x: 0, y: 0 },
      parameters: { schemaName: "Task", projectShortKey: "slug", apiBaseUrl: "https://dev-os" },
      settings: {},
    } as unknown as WorkflowNode;
    const upgraded = upgradeNode(stored);
    expect(upgraded.parameters).not.toHaveProperty("projectShortKey");
    expect(upgraded.parameters).not.toHaveProperty("apiBaseUrl");
    expect(upgraded.parameters).toHaveProperty("schemaName", "Task");
  });
});

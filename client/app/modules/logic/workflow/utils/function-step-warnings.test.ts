import { describe, expect, it } from "vitest";
import {
  canRunWithoutSignedInUser,
  functionStepWarnings,
  parseRoute,
  routeParameterNames,
} from "@/modules/logic/workflow/utils/function-step-warnings";
import type { IDeployedFunction } from "@/modules/logic/workflow/services/deployed-functions.service";
import type { WorkflowNode } from "@/modules/logic/workflow/models/node.model";

const trigger = (type: string, parameters: Record<string, unknown> = {}) =>
  ({ category: "trigger", type, parameters }) as unknown as WorkflowNode;

const privateFn: IDeployedFunction = {
  id: "orders",
  name: "orders",
  visibility: "private",
  triggers: ["http"],
  routes: [],
  access: null,
  needsSignedInCaller: true,
  hasAccessRules: false,
  canBeCalledOverHttp: true,
};

describe("function step warnings", () => {
  it("treats schedule, Action, email, data, error and anonymous webhook triggers as runs without a user", () => {
    for (const type of ["schedule", "blocksEvent", "email", "dataGateway", "errorTrigger"]) {
      expect(canRunWithoutSignedInUser([trigger(type)]), type).toBe(true);
    }
    expect(canRunWithoutSignedInUser([trigger("webhook", { authType: "none" })])).toBe(true);
    expect(canRunWithoutSignedInUser([trigger("webhook")])).toBe(true);
  });

  it("treats the Manual Trigger and a signed-in webhook as runs with a user", () => {
    expect(canRunWithoutSignedInUser([trigger("manual")])).toBe(false);
    expect(canRunWithoutSignedInUser([trigger("webhook", { authType: "blocksAuthentication" })])).toBe(false);
    expect(canRunWithoutSignedInUser([trigger("webhook", { authType: "blocksAuthorization" })])).toBe(false);
  });

  it("warns for a private function when any trigger can run without a user", () => {
    const nodes = [trigger("manual"), trigger("schedule")];
    expect(functionStepWarnings("orders", [privateFn], nodes)).toEqual([{ kind: "needsSignedInCaller" }]);
  });

  it("does not warn for a public function", () => {
    const publicFn = { ...privateFn, visibility: "public" as const, needsSignedInCaller: false };
    expect(functionStepWarnings("orders", [publicFn], [trigger("schedule")])).toEqual([]);
  });

  it("says when the function is not deployed or has no HTTP trigger", () => {
    expect(functionStepWarnings("gone", [privateFn], [])).toEqual([{ kind: "notDeployed", functionId: "gone" }]);
    expect(functionStepWarnings("orders", [{ ...privateFn, canBeCalledOverHttp: false }], [])).toEqual([
      { kind: "noHttpTrigger", functionId: "orders" },
    ]);
  });

  it("says nothing while the list is not loaded or no function is picked", () => {
    expect(functionStepWarnings("orders", undefined, [trigger("schedule")])).toEqual([]);
    expect(functionStepWarnings("", [privateFn], [trigger("schedule")])).toEqual([]);
  });

  it("reads a route and its path value names", () => {
    expect(parseRoute("GET /orders/:id")).toEqual({ method: "GET", path: "/orders/:id" });
    expect(parseRoute("")).toBeNull();
    expect(routeParameterNames("GET /shops/:shop/orders/:id/*")).toEqual(["shop", "id", "*"]);
  });
});

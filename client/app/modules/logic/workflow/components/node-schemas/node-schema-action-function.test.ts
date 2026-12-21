import { describe, expect, it, vi } from "vitest";

const { getClientCredentials } = vi.hoisted(() => ({ getClientCredentials: vi.fn() }));
vi.mock("@/modules/logic/workflow/services/iam.service", () => ({
  authClientService: { clients: { getClientCredentials } },
}));

import {
  CLIENT_CREDENTIAL_AUTH,
  NodeSchemaActionFunction,
  buildFunctionOptions,
  buildRouteOptions,
  buildWarningDetails,
  timeoutProblem,
} from "@/modules/logic/workflow/components/node-schemas/node-schema-action-function";
import { NodeSchemasDefinition } from "@/modules/logic/workflow/components/node-schemas/node-schemas";
import type { IDeployedFunction } from "@/modules/logic/workflow/services/deployed-functions.service";
import type { WorkflowNode } from "@/modules/logic/workflow/models/node.model";

const field = (key: string) => NodeSchemaActionFunction.schema.parameters.find((p) => p.key === key)!;

const fn = (extra: Partial<IDeployedFunction> = {}): IDeployedFunction => ({
  id: "orders",
  name: "Orders",
  visibility: "private",
  triggers: ["http"],
  routes: [],
  access: null,
  needsSignedInCaller: true,
  hasAccessRules: false,
  canBeCalledOverHttp: true,
  ...extra,
});

const trigger = (type: string, parameters: Record<string, unknown> = {}) =>
  ({ id: type, category: "trigger", type, parameters }) as unknown as WorkflowNode;

describe("NodeSchemaActionFunction (v3)", () => {
  it("is the v3 function action, and v1/v2 steps load through the same schema", () => {
    expect(NodeSchemaActionFunction.schema).toMatchObject({ type: "function", category: "action", version: "v3" });
    expect(NodeSchemasDefinition.actionfunctionv1).toBe(NodeSchemaActionFunction);
    expect(NodeSchemasDefinition.actionfunctionv2).toBe(NodeSchemaActionFunction);
    expect(NodeSchemasDefinition.actionfunctionv3).toBe(NodeSchemaActionFunction);
  });

  it("defaults to a POST by id with the input item as body and a 60 s wait", () => {
    expect(NodeSchemaActionFunction.defaults.parameters).toMatchObject({
      functionId: "",
      route: "",
      method: "POST",
      inputMode: "item",
      timeoutSeconds: 60,
      authenticationType: "",
      clientId: "",
    });
  });

  it("calls as the run's user by default and offers a client credential for runs without a user", () => {
    const options = field("authenticationType").options as { value: string }[];
    expect(options.map((option) => option.value)).toEqual(["", CLIENT_CREDENTIAL_AUTH]);
    expect(field("clientId").dependsOn).toEqual({ key: "authenticationType", value: CLIENT_CREDENTIAL_AUTH, operator: "equals" });
  });

  it("offers only active clients", async () => {
    getClientCredentials.mockResolvedValue([
      { itemId: "c1", name: "Nightly jobs", isActive: true },
      { itemId: "c2", name: "Old client", isActive: false },
    ]);
    const options = field("clientId").options as (data: Record<string, unknown>, config: unknown) => Promise<unknown>;
    await expect(options({}, {})).resolves.toEqual([{ value: "c1", label: "Nightly jobs" }]);
  });

  it("does not warn about a run without a user when the step calls as a client", () => {
    const data = { functionId: "orders", authenticationType: CLIENT_CREDENTIAL_AUTH };
    const details = buildWarningDetails([fn()], data, [trigger("schedule")]);
    expect(details.tone).toBeUndefined();
    expect(field("functionWarnings").detailsDependencies).toContain("authenticationType");
  });

  it("offers no header field that could carry the project key or token: the info says Blocks sets them", () => {
    expect(field("headers").info).toContain("x-blocks-key");
    expect(field("headers").info).toContain("Authorization");
  });

  it("shows the method only for a call by id and path values only for a route", () => {
    expect(field("method").dependsOn).toEqual({ key: "route", value: "" });
    expect(field("pathParameters").dependsOn).toEqual({ key: "route", value: "", operator: "notEquals" });
  });

  it("limits the wait to 1..120 s and tells how to do longer work", () => {
    expect(field("timeoutSeconds")).toMatchObject({ min: 1, max: 120, wholeNumber: true });
    expect(field("timeoutSeconds").info).toContain("ctx.queue.add");
    expect(timeoutProblem(60)).toBe("");
    expect(timeoutProblem(null)).toBe("");
    expect(timeoutProblem(121)).not.toBe("");
    expect(timeoutProblem(0)).not.toBe("");
  });

  it("lists deployed functions with their visibility and keeps a saved one that is gone, disabled", () => {
    const options = buildFunctionOptions([fn(), fn({ id: "hello", name: "hello", needsSignedInCaller: false, visibility: "public" })], "old-one");
    expect(options[0]).toMatchObject({ value: "old-one", disabled: true });
    expect(options[1]).toMatchObject({ value: "orders", label: "Orders (orders)", description: "Restricted or Signed-in — needs a token" });
    expect(options[2]).toMatchObject({ value: "hello", label: "hello", description: "Public — anyone can call it" });
  });

  it("shows the declared routes next to the Public/Restricted badge, and an empty state when nothing is deployed", () => {
    const routed = fn({ routes: [{ method: "GET", path: "/orders/:id" }, { method: "POST", path: "/orders" }] });
    expect(buildFunctionOptions([routed], "")[0].description).toBe("Restricted or Signed-in — needs a token · GET /orders/:id, POST /orders");
    expect(buildFunctionOptions([], "")).toEqual([{ value: "", label: "No deployed functions yet — deploy first", disabled: true }]);
    expect(buildFunctionOptions(undefined, "")).toEqual([]);
  });

  it("labels a saved function that is no longer in the live version", () => {
    expect(buildFunctionOptions([fn()], "gone")[0]).toMatchObject({ value: "gone", label: "gone — Not found in the live version", disabled: true });
    expect(buildWarningDetails([fn()], { functionId: "gone" }, [trigger("manual")]).message).toContain("not found in the live version");
  });

  it("offers the function's routes, or a call by id when it has none", () => {
    expect(buildRouteOptions([fn()], "orders")).toEqual([{ value: "", label: "Call by function id (orders)" }]);
    const routed = fn({ routes: [{ method: "GET", path: "/orders/:id" }] });
    expect(buildRouteOptions([routed], "orders")).toEqual([{ value: "GET /orders/:id", label: "GET /orders/:id" }]);
  });

  it("warns in the form when a private function is used by a workflow that can run without a user", () => {
    const details = buildWarningDetails([fn()], { functionId: "orders" }, [trigger("schedule")]);
    expect(details.tone).toBe("warning");
    expect(details.message).toBe(
      "This function is Restricted or Signed-in: the call needs a valid token (a signed-in user's, or a client's). Runs started by a user carry it; runs started by a schedule, an action, a webhook without sign-in, or a function have no user and will get 401.",
    );
  });

  it("shows the Private hint as plain text (no warning) when the workflow always has a signed-in user", () => {
    const details = buildWarningDetails([fn()], { functionId: "orders" }, [trigger("manual")]);
    expect(details.tone).toBeUndefined();
    expect(details.message).toContain("This function is Restricted or Signed-in: the call needs a valid token (a signed-in user's, or a client's).");
  });

  it("says a Public function can be called by anyone, and nothing before a function is picked", () => {
    const hello = fn({ id: "hello", needsSignedInCaller: false, visibility: "public" });
    expect(buildWarningDetails([hello], { functionId: "hello" }, [trigger("schedule")])).toEqual({ fields: [], message: "This function is Public: anyone can call it." });
    expect(buildWarningDetails([hello], { functionId: "" }, [trigger("schedule")])).toEqual({ fields: [] });
  });

  it("names the roles and permissions a starting user needs", () => {
    const guarded = fn({ hasAccessRules: true, access: { roles: ["admin"], permissions: ["orders.read"], roleMatch: "any", permissionMatch: "any", combine: "or" } });
    const details = buildWarningDetails([guarded], { functionId: "orders" }, [trigger("manual")]);
    expect(details.message).toContain("role admin, permission orders.read");
    expect(details.message).toContain("403");
  });
});

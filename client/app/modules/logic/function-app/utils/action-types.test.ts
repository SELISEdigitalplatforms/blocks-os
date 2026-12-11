import { describe, expect, it } from "vitest";
import { actionTypesFile, actionTypesOf, functionTargetsOf, parseActions } from "@/modules/logic/function-app/utils/action-types";

const ORDER = { name: "order.created", payload: { orderId: "string", total: "number", tags: "string[]", extra: "object", rows: "object[]", ok: "boolean", ids: "number[]" } };

describe("parseActions", () => {
  it("ReadsValidDeclarations", () => {
    expect(parseActions(JSON.stringify([ORDER]))).toEqual([ORDER]);
  });

  it("LeavesOutInvalidNamesFieldsAndTypes_AndDuplicates", () => {
    const text = JSON.stringify([
      { name: "fn.bad", payload: {} },
      { name: "Bad", payload: {} },
      { name: "a.ok", payload: { "bad-field": "string" } },
      { name: "a.ok", payload: { x: "date" } },
      { name: "a.fine", payload: { x: "string" } },
      { name: "a.fine", payload: { y: "number" } },
      null,
    ]);
    expect(parseActions(text)).toEqual([{ name: "a.fine", payload: { x: "string" } }]);
  });

  it("BrokenOrEmptyText_ReadsAsNoActions", () => {
    expect(parseActions("{ not json")).toEqual([]);
    expect(parseActions('{"a":1}')).toEqual([]);
    expect(parseActions("")).toEqual([]);
    expect(parseActions(undefined)).toEqual([]);
  });
});

describe("actionTypesFile", () => {
  it("FillsTheSdkInterfaces_WithTheBackendTypeMapping", () => {
    const text = actionTypesFile(parseActions(JSON.stringify([ORDER])), ["notify"]);
    expect(text).toContain("declare module '@seliseblocks/client/functions' {");
    expect(text).toContain(
      '"order.created": { orderId?: string; total?: number; tags?: string[]; extra?: Record<string, unknown>; rows?: Array<Record<string, unknown>>; ok?: boolean; ids?: number[]; };',
    );
    expect(text).toContain('"notify": Record<string, unknown>;');
    expect(text.trimEnd().endsWith("export {};")).toBe(true);
  });

  it("NoActions_GivesEmptyInterfaces", () => {
    expect(actionTypesFile([], [])).toContain("interface FnWorkflowActions {\n  }");
  });
});

describe("workspace snapshot", () => {
  const CODE = "export default async () => ({});";
  const snapshot = new Map([
    [".blocks/actions.json", JSON.stringify([ORDER])],
    [".blocks/functions/notify.json", JSON.stringify({ triggers: ["action"] })],
    ["functions/notify.ts", CODE],
    ["functions/billing/web.ts", CODE],
    [".blocks/functions/web.json", JSON.stringify({ triggers: ["http"] })],
    [".blocks/functions/orphan.json", JSON.stringify({ triggers: ["action"] })],
    ["middleware/audit.ts", CODE],
  ]);

  it("FunctionTargets_AreEveryFunction_WhateverItsTriggers", () => {
    // Background jobs need no setting (2026-12-11); a settings file without code is not a function.
    expect(functionTargetsOf(snapshot)).toEqual(["notify", "web"]);
  });

  it("ActionTypesOf_UsesActionsAndTargets", () => {
    const text = actionTypesOf(snapshot);
    expect(text).toContain('"order.created"');
    expect(text).toContain('"notify"');
    expect(text).toContain('"web"');
  });
});

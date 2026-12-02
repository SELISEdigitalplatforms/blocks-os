import { describe, expect, it } from "vitest";

import {
  NodeSchemaActionFunction,
} from "@/modules/logic/workflow/components/node-schemas/node-schema-action-function";

const field = (key: string) => NodeSchemaActionFunction.schema.parameters.find((p) => p.key === key)!;

describe("NodeSchemaActionFunction", () => {
  it("declares the function node's type/category/version", () => {
    expect(NodeSchemaActionFunction.schema.type).toBe("function");
    expect(NodeSchemaActionFunction.schema.category).toBe("action");
    expect(NodeSchemaActionFunction.schema.version).toBe("v1");
  });

  it("defaults to item input mode with no function selected", () => {
    expect(NodeSchemaActionFunction.defaults.parameters).toEqual({
      functionId: "",
      inputMode: "item",
      inputExpression: "",
    });
  });

  it("requires a function to be selected", () => {
    expect(field("functionId").required).toBe(true);
  });

  it("only shows the input JSON editor and its help when inputMode is expression", () => {
    expect(field("inputExpression").dependsOn).toEqual({ key: "inputMode", value: "expression" });
    expect(field("inputJsonNotes").dependsOn).toEqual({ key: "inputMode", value: "expression" });
  });

  it("presents the custom input as a JSON editor with a worked placeholder", () => {
    // A payload, not a one-line expression: the same editor the Proxy and HTTP nodes use for a
    // body, so it is multi-line, validates the JSON and highlights {{ }} placeholders.
    const editor = field("inputExpression");
    expect(editor.type).toBe("json-code-editor");
    expect(editor.placeholder).toContain("{{$json.");
    expect(editor.info).toBeTruthy();
  });

  it("explains the placeholder syntax in an expandable note", () => {
    const notes = field("inputJsonNotes");
    expect(notes.type).toBe("callout-accordion-display");
    const value = notes.displayValue!({}, {} as never) as { title: string; description: unknown };
    expect(value.title).toBe("How to build the input");
    expect(value.description).toBeDefined();
    // Never persisted: a mode change cascades defaults into every dependent field.
    expect(notes.transient).toBe(true);
  });

  it("gives every user-facing field a tooltip", () => {
    for (const key of ["functionId", "inputMode", "inputExpression"]) {
      expect(field(key).info, key).toBeTruthy();
    }
  });

  it("offers no wait setting — the step waits for the run, and that is not a choice", () => {
    // A step that waits a different length of time from the run it started either abandons a run
    // that goes on to execute and fire its output actions, or idles past one that cannot still be
    // in flight. Neither is a decision worth offering.
    expect(
      NodeSchemaActionFunction.schema.parameters.find((p) => p.key === "waitTimeoutSec"),
    ).toBeUndefined();
    expect(NodeSchemaActionFunction.defaults.parameters).not.toHaveProperty("waitTimeoutSec");
  });

  it("labels the input modes by what the function receives", () => {
    expect(field("inputMode").options).toEqual([
      { label: "Previous step's output", value: "item" },
      { label: "Custom JSON", value: "expression" },
    ]);
  });

  const loadOptions = (data: Record<string, unknown> = {}) =>
    (field("functionId").options as (data: unknown, config: unknown) => Promise<unknown>)(data, {});

  it("offers nothing new to pick: the old runner is gone", async () => {
    await expect(loadOptions()).resolves.toEqual([]);
    await expect(loadOptions({ functionId: "" })).resolves.toEqual([]);
  });

  it("keeps the function the node already uses, disabled and labelled as not available", async () => {
    // Leaving it out would wipe the node's selection, since SelectField drops a value it cannot find.
    await expect(loadOptions({ functionId: "fn_3" })).resolves.toEqual([
      { value: "fn_3", label: "fn_3 — not available", disabled: true },
    ]);
  });

  it("treats a node with no saved function id as having none to keep", async () => {
    await expect(loadOptions({ functionId: 42 })).resolves.toEqual([]);
  });

  it("has an identity transform and a guide, like every other node schema", () => {
    expect(typeof NodeSchemaActionFunction.transform).toBe("function");
    const node = { parameters: { functionId: "fn_1" } };
    expect(NodeSchemaActionFunction.transform!(node as never)).toBe(node);
    expect(NodeSchemaActionFunction.guide).toBeDefined();
  });
});

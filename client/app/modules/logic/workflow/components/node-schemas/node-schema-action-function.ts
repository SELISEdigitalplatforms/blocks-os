import React from "react";
import { NodeGuideActionFunction } from "@/modules/logic/workflow/components/node-guides";
import { NodeSchemaDefinition } from "@/modules/logic/workflow/components/node-schemas/node-schema.type";
import { SelectOption } from "@/modules/logic/workflow/components/node-inspector/form-builder/form-field.types";
import { tStatic } from "@seliseblocks/genesis-os";
import { renderRichText } from "@/modules/logic/lib/rich-text";

const LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE = "logic.workflow.nodes.schemas";

const CODE_CLASS = "bg-muted px-1.5 py-0.5 rounded-md text-sm font-mono text-primary font-semibold";
const code = (text: string) => React.createElement("code", { className: CODE_CLASS }, text);

const INPUT_JSON_PLACEHOLDER = `{
  "orderId": {{$json.orderId}},
  "email": "{{$json.customer.email}}",
  "source": "workflow"
}`;

/** The function id the node already uses; anything that is not a string counts as none. */
const selectedFunctionId = (data: Record<string, unknown>): string =>
  typeof data.functionId === "string" ? data.functionId : "";

/**
 * The function picker. The old function runner this step called was removed (every tenant runs on the Function
 * App, which has no workflow step yet), so there is nothing new to pick and the step fails when it runs.
 *
 * The function the node already uses stays in the list, disabled and labelled: `SelectField` clears any stored
 * value it cannot find among the options, so leaving it out would wipe the selection just by opening the node.
 */
const loadFunctionOptions = async (data: Record<string, unknown> = {}): Promise<SelectOption[]> => {
  const selectedId = selectedFunctionId(data);
  if (!selectedId) return [];
  return [
    {
      value: selectedId,
      label: tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_FUNCTION.NOT_AVAILABLE", { name: selectedId }),
      disabled: true,
    },
  ];
};

export const NodeSchemaActionFunction: NodeSchemaDefinition = {
  guide: NodeGuideActionFunction,
  schema: {
    type: "function",
    category: "action",
    version: "v1",
    parameters: [
      {
        id: "functionId",
        type: "select",
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_FUNCTION.FUNCTION"); },
        get info() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_FUNCTION.THE_DEPLOYED_FUNCTION_THIS"); },
        key: "functionId",
        get placeholder() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_FUNCTION.SELECT_A_DEPLOYED_FUNCTION"); },
        required: true,
        searchable: true,
        options: loadFunctionOptions,
      },
      {
        id: "inputMode",
        type: "select",
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_FUNCTION.INPUT"); },
        get info() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_FUNCTION.WHAT_THE_FUNCTION_RECEIVES"); },
        key: "inputMode",
        options: [
          { get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_FUNCTION.PREVIOUS_STEP_S_OUTPUT"); }, value: "item" },
          { get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_FUNCTION.CUSTOM_JSON"); }, value: "expression" },
        ],
      },
      {
        id: "input-json-notes",
        type: "callout-accordion-display",
        key: "inputJsonNotes",
        // Display-only. Without this, switching the mode would cascade a `null` for this key
        // into the node's saved parameters (cascadeFieldResets writes every dependent field).
        transient: true,
        dependsOn: { key: "inputMode", value: "expression" },
        displayValue: () => ({
          title: tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_FUNCTION.HOW_TO_BUILD_THE"),
          description: React.createElement("span", null, ...renderRichText(tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_FUNCTION.WRITE_THE_JSON_THE"), [code, code, code, code, code])),
        }),
      },
      {
        id: "inputExpression",
        type: "json-code-editor",
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_FUNCTION.INPUT_JSON"); },
        get info() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_FUNCTION.THE_PAYLOAD_HANDED_TO"); },
        key: "inputExpression",
        placeholder: INPUT_JSON_PLACEHOLDER,
        height: 168,
        dependsOn: { key: "inputMode", value: "expression" },
      },
    ],
    settings: [],
  },
  defaults: {
    parameters: {
      functionId: "",
      inputMode: "item",
      inputExpression: "",
    },
    settings: {},
  },
  transform: (node) => node,
};

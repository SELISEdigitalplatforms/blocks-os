// Import files for the Manual Trigger spec (blocks-os-net-react#165 §10, tests/03-workflow/manual-trigger.spec.ts).
// Same import file shape as support/filter-fixtures.ts; node and edge ids are rewritten on import, so the spec finds
// nodes by name.
//
// - A: "Start" (Manual Trigger v2, imported with stray parameters and no pinData) → "Stamp" (Set Field stamp = "ok-161").
//   The server stores a Manual Trigger's parameters as {} (Phase 1 #164, rule 3a), which §10 step 1 checks.
// - B: "Hook" (Webhook v2, Authentication None, Standard format, answers at once: "Queued") → "Echo" (Set Field
//   passing the item through).

import type { ImportEdge, ImportNode, WorkflowImportFile } from "./filter-fixtures";

export const MANUAL_NODE_NAMES = {
  start: "Start",
  stamp: "Stamp",
  added: "Manual Trigger2",
} as const;
export const HOOK_NODE_NAMES = { hook: "Hook", echo: "Echo" } as const;

/** The value "Stamp" sets, read back from its output after the manual run (§10 step 3). */
export const STAMP_VALUE = "ok-161";

const singleHandle = () => ({
  sources: [{ key: "source", label: "" }],
  targets: [{ key: "target", label: "" }],
});

const edge = (source: string, target: string): ImportEdge => ({
  id: `xy-edge__${source}-${target}`,
  source,
  target,
  sourceHandle: "source",
  targetHandle: "target",
});

const setFieldNode = (
  id: string,
  name: string,
  x: number,
  fields: { key: string; type: string; value: string }[],
): ImportNode => ({
  id,
  name,
  category: "transform",
  type: "setfield",
  version: "v2",
  position: { x, y: 0 },
  handle: singleHandle(),
  parameters: {
    mode: "manual_mapping",
    manualMappingFields: fields,
    includeOtherFields: fields.length === 0,
    otherFieldsMode: "all",
    includedFields: "",
    excludeFields: "",
  },
  settings: {},
  pinData: null,
});

const A_IDS = { start: "e2emanualstart0000000000000001", stamp: "e2emanualstamp0000000000000001" };
const B_IDS = { hook: "e2emanualhook00000000000000001", echo: "e2emanualecho00000000000000001" };

/** A node of the import file without `pinData` at all (§10 fixture A: "pinData absent"). */
type NodeWithoutPinData = Omit<ImportNode, "pinData">;
type ImportFileWithoutPinData = Omit<WorkflowImportFile, "nodes"> & {
  nodes: (ImportNode | NodeWithoutPinData)[];
};

/** Workflow A: Manual Trigger "Start" → Set Field "Stamp". */
export function manualWorkflowFile(name: string): WorkflowImportFile {
  const start: NodeWithoutPinData = {
    id: A_IDS.start,
    name: MANUAL_NODE_NAMES.start,
    category: "trigger",
    type: "manual",
    version: "v2",
    position: { x: 0, y: 0 },
    handle: { sources: [{ key: "source", label: "" }], targets: [] },
    // Stray values on purpose: the server must store {} for a Manual Trigger (§10 step 1).
    parameters: { authType: "none", x: "y" },
    settings: {},
  };
  const file: ImportFileWithoutPinData = {
    name,
    settings: {},
    nodes: [
      start,
      setFieldNode(A_IDS.stamp, MANUAL_NODE_NAMES.stamp, 260, [
        { key: "stamp", type: "string", value: STAMP_VALUE },
      ]),
    ],
    edges: [edge(A_IDS.start, A_IDS.stamp)],
  };
  // importWorkflowFile only serialises the file; the missing pinData is the point of this fixture.
  return file as WorkflowImportFile;
}

/** Workflow B: Webhook "Hook" (Authentication None, Standard, answers "Queued") → Set Field "Echo". */
export function hookWorkflowFile(name: string): WorkflowImportFile {
  return {
    name,
    settings: {},
    nodes: [
      {
        id: B_IDS.hook,
        name: HOOK_NODE_NAMES.hook,
        category: "trigger",
        type: "webhook",
        version: "v2",
        position: { x: 0, y: 0 },
        handle: { sources: [{ key: "source", label: "" }], targets: [] },
        // node-schema-trigger-webhook-v1.ts defaults; "immediate" queues the run and answers
        // { executionId, status: "Queued" } (WorkflowExecutionService webhook intake).
        parameters: {
          httpMethod: "POST",
          authType: "none",
          requestFormat: "standard",
          httpResponseMode: "immediate",
          httpResponseData: "all",
          organizationId: "",
          roles: { operator: "all", values: [] },
          permissions: { operator: "any", values: [] },
          authorizationMode: "RolesOnly",
          path: B_IDS.hook,
        },
        settings: {},
        pinData: null,
      },
      setFieldNode(B_IDS.echo, HOOK_NODE_NAMES.echo, 260, []),
    ],
    edges: [edge(B_IDS.hook, B_IDS.echo)],
  };
}

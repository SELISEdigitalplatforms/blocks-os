// Files for the workflow export and import spec (blocks-os-net-react#284 §10,
// tests/03-workflow/workflow-transfer.spec.ts).
//
// - transferWorkflowFile: a legacy (v0) console file `{ name, settings, nodes, edges }`: Webhook "Hook" → HTTP Request
//   "Call" with `Authorization: {{$VAR.e2e_missing}}` (a secret the project does not have) and pin data (dropped on
//   import, never exported).
// - wrongFormatFile: an envelope of another feature (Scheduler), refused with WRONG_FORMAT.

import type { WorkflowImportFile } from "./filter-fixtures";

export const MISSING_SECRET = "e2e_missing";
export const MISSING_SECRET_HEADER = `{{$VAR.${MISSING_SECRET}}}`;

export const TRANSFER_NODE_NAMES = { webhook: "Hook", http: "Call" } as const;

const HOOK_ID = "e2etransferhook0000000000000001";
const CALL_ID = "e2etransfercall0000000000000001";

export function transferWorkflowFile(name: string): WorkflowImportFile {
  return {
    name,
    settings: {},
    nodes: [
      {
        id: HOOK_ID,
        name: TRANSFER_NODE_NAMES.webhook,
        category: "trigger",
        type: "webhook",
        version: "v1",
        position: { x: 0, y: 0 },
        handle: { sources: [{ key: "source", label: "" }], targets: [] },
        parameters: {
          httpMethod: "POST",
          authType: "none",
          httpResponseMode: "immediate",
          httpResponseData: "all",
          organizationId: "",
          roles: { operator: "all", values: [] },
          permissions: { operator: "any", values: [] },
          authorizationMode: "RolesOnly",
          path: HOOK_ID,
        },
        settings: {},
        pinData: null,
      },
      {
        id: CALL_ID,
        name: TRANSFER_NODE_NAMES.http,
        category: "action",
        type: "httpRequest",
        version: "v1",
        position: { x: 300, y: 0 },
        handle: {
          sources: [{ key: "source", label: "" }],
          targets: [{ key: "target", label: "" }],
        },
        parameters: {
          httpMethod: "GET",
          url: "https://x.example/api",
          haveQueryParameters: false,
          queryParameters: {},
          haveHeaders: true,
          headers: { Authorization: MISSING_SECRET_HEADER },
          authenticationType: "none",
          clientId: "",
          havebody: false,
        },
        settings: {},
        // ImportNode only types `null`; a v0 file may carry pin data, which the import drops.
        pinData: [{ pinned: true }] as unknown as null,
      },
    ],
    edges: [
      {
        id: `xy-edge__${HOOK_ID}-${CALL_ID}`,
        source: HOOK_ID,
        target: CALL_ID,
        sourceHandle: "source",
        targetHandle: "target",
      },
    ],
  };
}

export function wrongFormatFile(): Record<string, unknown> {
  return {
    format: "blocks.logic.schedule-export",
    schemaVersion: 1,
    exportedAt: new Date().toISOString(),
    items: [{ name: "e2e schedule" }],
    secretNames: [],
    maskedValues: [],
  };
}

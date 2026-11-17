/**
 * TypeScript mirror of ../features.mjs — keep both files in sync when adding features.
 * The runner reads features.mjs; this file is for IDE autocomplete in specs if needed.
 */
export type LogicFeature = {
  id: string
  name: string
  enabled: boolean
  spec: string
}

export const LOGIC_FEATURES: LogicFeature[] = [
  { id: "overview", name: "Overview — dashboard", enabled: true, spec: "logic/tests/01-overview/overview-flow.spec.ts" },
  {
    id: "schedules",
    name: "Schedules — list, create, edit, executions",
    enabled: true,
    spec: "logic/tests/02-schedules/schedules-flow.spec.ts",
  },
  {
    id: "workflow",
    name: "Workflow — list, create, rename, duplicate, delete, editor",
    enabled: true,
    spec: "logic/tests/03-workflow/workflow.spec.ts",
  },
  { id: "filter-node", name: "Workflow — Filter node", enabled: true, spec: "logic/tests/03-workflow/filter-node.spec.ts" },
  {
    id: "iam-user-node",
    name: "Workflow — IAM User node",
    enabled: true,
    spec: "logic/tests/03-workflow/iam-user-node.spec.ts",
  },
  {
    id: "code-node-time-zones",
    name: "Workflow — Code node time zones",
    enabled: true,
    spec: "logic/tests/03-workflow/code-node-time-zones.spec.ts",
  },
  {
    id: "action-trigger-os-link",
    name: "Workflow — Action trigger link to Blocks OS",
    enabled: true,
    spec: "logic/tests/03-workflow/action-trigger-os-link.spec.ts",
  },
  {
    id: "monaco-editors",
    name: "Functions — bundled Monaco editors",
    enabled: true,
    spec: "logic/tests/04-functions/monaco-editors.spec.ts",
  },
  {
    id: "api-paths",
    name: "Logic API — paths that used to fail with 500",
    enabled: true,
    spec: "logic/tests/05-api/api-paths-without-500.spec.ts",
  },
]

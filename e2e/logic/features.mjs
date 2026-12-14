/**
 * Logic E2E feature list — edit `enabled` and order here.
 *
 * The old list named `tests/workflow/*.spec.ts` files that never existed (stale since the suite was
 * renumbered); this one names the specs that are on disk, in suite order. Paths are relative to `e2e/logic/`
 * (the folder of this suite's `playwright.config.ts`).
 * `support/features.ts` mirrors this list for IDE autocomplete: keep both in sync.
 *
 * Run: npm run test:logic:features (from e2e/), which runs `run-e2e.mjs`.
 * Env: E2E_FEATURES=overview,schedules  or  E2E_FEATURES=all
 */

/** @type {{ id: string, name: string, enabled: boolean, spec: string }[]} */
export const LOGIC_FEATURES = [
  {
    id: "overview",
    name: "Overview — dashboard",
    enabled: true,
    spec: "tests/01-overview/overview-flow.spec.ts",
  },
  {
    id: "schedules",
    name: "Schedules — list, create, edit, executions",
    enabled: true,
    spec: "tests/02-schedules/schedules-flow.spec.ts",
  },
  {
    id: "workflow",
    name: "Workflow — list, create, rename, duplicate, delete, editor",
    enabled: true,
    spec: "tests/03-workflow/workflow.spec.ts",
  },
  {
    id: "filter-node",
    name: "Workflow — Filter node",
    enabled: true,
    spec: "tests/03-workflow/filter-node.spec.ts",
  },
  {
    id: "iam-user-node",
    name: "Workflow — IAM User node",
    enabled: true,
    spec: "tests/03-workflow/iam-user-node.spec.ts",
  },
  {
    id: "code-node-time-zones",
    name: "Workflow — Code node time zones",
    enabled: true,
    spec: "tests/03-workflow/code-node-time-zones.spec.ts",
  },
  {
    id: "data-action-rest",
    name: "Workflow — Data Action REST mode",
    enabled: true,
    spec: "tests/03-workflow/data-action-rest.spec.ts",
  },
  {
    id: "http-request-bodies",
    name: "Workflow — HTTP Request body types",
    enabled: true,
    spec: "tests/03-workflow/http-request-bodies.spec.ts",
  },
  {
    id: "action-trigger-os-link",
    name: "Workflow — Action trigger link to Blocks OS",
    enabled: true,
    spec: "tests/03-workflow/action-trigger-os-link.spec.ts",
  },
  {
    id: "manual-trigger",
    name: "Workflow — Manual Trigger and Execute Workflow",
    enabled: true,
    spec: "tests/03-workflow/manual-trigger.spec.ts",
  },
  {
    id: "monaco-editors",
    name: "Functions — bundled Monaco editors",
    enabled: true,
    spec: "tests/04-functions/monaco-editors.spec.ts",
  },
  {
    id: "api-paths",
    name: "Logic API — paths that used to fail with 500",
    enabled: true,
    spec: "tests/05-api/api-paths-without-500.spec.ts",
  },
  {
    id: "file-parent-directory",
    name: "Storage — file responses return the real parent directory",
    enabled: true,
    spec: "tests/06-storage/file-parent-directory-227.spec.ts",
  },
  {
    id: "get-files-per-id",
    name: "Storage — get-files returns one entry per requested id",
    enabled: true,
    spec: "tests/06-storage/get-files-per-id-310.spec.ts",
  },
];

export function resolveEnabledFeatures() {
  const override = process.env.E2E_FEATURES?.trim();

  if (!override || override === "all") {
    return LOGIC_FEATURES.filter((feature) => feature.enabled);
  }

  const ids = override
    .split(",")
    .map((id) => id.trim())
    .filter(Boolean);
  /** @type {typeof LOGIC_FEATURES} */
  const selected = [];

  for (const id of ids) {
    const feature = LOGIC_FEATURES.find((entry) => entry.id === id);
    if (!feature) {
      throw new Error(
        `Unknown E2E feature "${id}". Valid ids: ${LOGIC_FEATURES.map((f) => f.id).join(", ")}`,
      );
    }
    selected.push(feature);
  }

  return selected;
}

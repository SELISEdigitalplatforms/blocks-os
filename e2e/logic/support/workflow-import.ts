import { expect, type Page } from "@playwright/test";
import { ConfirmationModalComponent } from "../po/components/confirmation-modal.component";
import { WorkflowEditorPage } from "../po/pages/workflow-editor.page";
import { WorkflowListPage } from "../po/pages/workflow-list.page";
import { sharedProjectBase, type ConsoleApi } from "./console-api";
import type { WorkflowImportFile } from "./filter-fixtures";
import { openWorkflowList, waitForRowsLoaded } from "./workflow-helpers";
import {
  applyImport,
  chooseImportFile,
  expectReview,
  openImportDialog,
  waitForImportedWorkflow,
} from "./workflow-transfer";

export type ImportedWorkflow = { name: string; url: string; workflowId: string };

function slug(name: string): string {
  return (
    name
      .toLowerCase()
      .replace(/[^a-z0-9]+/g, "-")
      .replace(/^-+|-+$/g, "") || "workflow"
  );
}

/**
 * Import a workflow file through the workflow list's Import dialog and land in its editor
 * (blocks-os-net-react#284 §10): Import → set the file → Review → Import → the new workflow's id
 * from the workflow list (polled by name, up to 5 minutes) → open `workflow/<new id>`.
 *
 * The file is a legacy (v0) `{ name, settings, nodes, edges }` file; the server reads it as one
 * item. The new workflow is found by its exact name, so `file.name` must be unique (the import
 * itself always creates a new workflow).
 */
export async function importWorkflowFile(
  page: Page,
  file: WorkflowImportFile,
): Promise<ImportedWorkflow> {
  await openWorkflowList(page);

  const dialog = await openImportDialog(page);
  await chooseImportFile(dialog, `${slug(file.name)}.json`, file);
  await expectReview(dialog);
  const { api } = await applyImport(page, dialog);
  const workflowId = await waitForImportedWorkflow(api, file.name);

  const url = `${sharedProjectBase()}/workflow/${workflowId}`;
  await page.goto(url, { waitUntil: "domcontentloaded" });
  const editor = new WorkflowEditorPage(page);
  await expect(editor.editorTab).toBeVisible({ timeout: 30_000 });
  return { name: file.name, url, workflowId };
}

/**
 * Delete a workflow from its editor: header ⋮ menu → Delete → "Yes" (workflow-details.tsx,
 * delete-workflow.tsx, shared ConfirmationModal).
 */
export async function deleteWorkflowAt(page: Page, workflow: ImportedWorkflow): Promise<void> {
  const editor = new WorkflowEditorPage(page);
  const modal = new ConfirmationModalComponent(page);

  await page.goto(workflow.url, { waitUntil: "domcontentloaded" });
  await expect(editor.editorTab).toBeVisible({ timeout: 30_000 });
  await editor.editorTab.click();

  await editor.openHeaderMenu();
  await page.getByRole("menuitem", { name: "Delete" }).click();
  await modal.expectOpen("Delete Workflow");
  await modal.clickConfirm();
  await expect(page.getByText("Workflow deleted successfully").first()).toBeVisible({
    timeout: 15_000,
  });
}

/**
 * Delete a workflow by its exact name from the workflow list, for an import that created the
 * workflow but never reached its editor. Does nothing when no row has that name.
 */
export async function deleteWorkflowNamed(page: Page, name: string): Promise<void> {
  const list = new WorkflowListPage(page);
  const modal = new ConfirmationModalComponent(page);

  await openWorkflowList(page);
  await list.searchBy(name);
  await waitForRowsLoaded(page);
  const row = page.getByRole("row").filter({ has: page.getByText(name, { exact: true }) });
  if ((await row.count()) === 0) return;

  await list.openRowMenu(row.first());
  await list.clickRowMenuItem("Delete");
  await modal.clickConfirm();
  await expect(page.getByText("Workflow deleted successfully").first()).toBeVisible({
    timeout: 15_000,
  });
}

/**
 * Give one node of a saved workflow pin data again, through the editor's own save call (Workflow/Get, then
 * Workflow/Update with the same nodes), and reload the editor. Drift from 4300f126 (#284 workflow import): the
 * import never carries pinData (WorkflowLegacyReader and WorkflowImportApplyHandler remove it), so a fixture that
 * needs a pinned trigger sets it after the import.
 */
export async function pinNodeData(
  page: Page,
  api: Pick<ConsoleApi, "get" | "put">,
  workflow: ImportedWorkflow,
  nodeName: string,
  items: unknown[],
): Promise<void> {
  const read = await api.get(
    `/api/logic/Workflow/Get?WorkflowId=${encodeURIComponent(workflow.workflowId)}`,
  );
  expect(read.ok(), `Workflow/Get answered HTTP ${read.status()}`).toBeTruthy();
  const { data } = (await read.json()) as {
    data?: { name?: string; nodes?: Record<string, unknown>[]; edges?: unknown[] };
  };
  const nodes = data?.nodes ?? [];
  expect(
    nodes.filter((node) => node.name === nodeName),
    `one node named ${nodeName}`,
  ).toHaveLength(1);
  const update = await api.put("/api/logic/Workflow/Update", {
    itemId: workflow.workflowId,
    name: data?.name,
    edges: data?.edges,
    nodes: nodes.map((node) => (node.name === nodeName ? { ...node, pinData: items } : node)),
  });
  expect(update.ok(), `Workflow/Update answered HTTP ${update.status()}`).toBeTruthy();
  const answer = (await update.json()) as { isSuccess?: boolean; errors?: unknown };
  expect(
    answer.isSuccess,
    `Workflow/Update (errors: ${JSON.stringify(answer.errors ?? null)})`,
  ).toBe(true);
  await page.goto(workflow.url, { waitUntil: "domcontentloaded" });
  await expect(new WorkflowEditorPage(page).editorTab).toBeVisible({ timeout: 30_000 });
}

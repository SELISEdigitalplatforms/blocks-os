import { expect, type Page } from "@playwright/test";
import { ConfirmationModalComponent } from "../po/components/confirmation-modal.component";
import { WorkflowEditorPage } from "../po/pages/workflow-editor.page";
import { WorkflowListPage } from "../po/pages/workflow-list.page";
import { sharedProjectBase } from "./console-api";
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

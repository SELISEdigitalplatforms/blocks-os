import type { Page, Route } from "@playwright/test";
import { test, expect } from "../../support/test-base";
import { sharedProjectBase, signedInConsoleApi, type ConsoleApi } from "../../support/console-api";
import {
  MISSING_SECRET,
  transferWorkflowFile,
  wrongFormatFile,
} from "../../support/workflow-transfer-fixtures";
import {
  deleteWorkflowAt,
  deleteWorkflowNamed,
  importWorkflowFile,
  type ImportedWorkflow,
} from "../../support/workflow-import";
import {
  applyImport,
  chooseImportFile,
  expectFinishedToastOrBlocked,
  expectReview,
  isPost,
  openImportDialog,
  recordToast,
  waitForImportedWorkflow,
  workflowsNamed,
} from "../../support/workflow-transfer";
import { openWorkflowList, waitForRowsLoaded } from "../../support/workflow-helpers";
import { WorkflowEditorPage, WorkflowListPage } from "../../po";

/**
 * Workflow export and import on dev — blocks-os-net-react#284 §10 steps 1–8 (Phase 3 of story #258, on S1 and S2).
 *
 * - The file: support/workflow-transfer-fixtures.ts (a legacy v0 file: Webhook → HTTP Request with
 *   `Authorization: {{$VAR.e2e_missing}}` and pin data).
 * - Export files cannot be downloaded: exports are checked up to "Export started" and the "export ready" toast.
 *   Imported workflows are found by name in the workflow list (Workflow/GetAll).
 * - "export finished" / "import finished" toasts need P2 (S2's seed-root.js steps on dev); without it those waits
 *   are recorded as `blocked` annotations, not failures (§10 prerequisites).
 *
 * Not run here (12.2 covers them): view masking (C1, C2), the 201-item and 5 MiB limits (C7, C8), stale references
 * (C5), the legacy queued message (C6 second half) and an insert refused by policy (C15).
 */

const SECRET_MISSING_TEXT = `The secret ${MISSING_SECRET} is not in this environment. Add a secret with this name in Blocks OS Secrets.`;
/** How long a job's "finished" toast is waited for, from the request on (the job itself is polled up to 5 minutes). */
const JOB_WAIT = 2 * 60_000;
const WRONG_FORMAT_TEXT = "This file is not a blocks.logic.workflow-export export file.";

type WorkflowView = {
  itemId: string;
  name: string;
  description?: string | null;
  isPublished?: boolean;
};

async function getWorkflow(api: ConsoleApi, id: string): Promise<WorkflowView> {
  const response = await api.get(`/api/logic/Workflow/Get?WorkflowId=${encodeURIComponent(id)}`);
  expect(response.ok(), `Workflow/Get answered HTTP ${response.status()}`).toBeTruthy();
  return ((await response.json()) as { data: WorkflowView }).data;
}

/** A workflow list row by its exact name. */
const rowNamed = (page: Page, name: string) =>
  page.getByRole("row").filter({ has: page.getByText(name, { exact: true }) });

test.describe("workflow — export and import (blocks-os-net-react#284)", () => {
  test("§10 steps 1–8: v0 preview, cancel, import, editor export, export selected, re-import, refusals", async ({
    page,
  }, testInfo) => {
    test.setTimeout(30 * 60_000);
    await page.setViewportSize({ width: 1440, height: 900 });

    const stamp = Date.now();
    const prefix = `e2e-transfer-284-${stamp}`;
    const names = { a: `${prefix}-a`, b: `${prefix}-b` };
    const fileA = transferWorkflowFile(names.a);
    const editor = new WorkflowEditorPage(page);
    const list = new WorkflowListPage(page);

    let api: ConsoleApi | undefined;
    const created: ImportedWorkflow[] = [];
    let workflowA: ImportedWorkflow | undefined;
    let primaryFailure = false;

    const screenshot = async (name: string) =>
      testInfo.attach(name, { body: await page.screenshot(), contentType: "image/png" });

    try {
      await test.step("[Setup] Signed-in console API (reads and the §10 step 7 calls)", async () => {
        api = await signedInConsoleApi(page, {
          route: "workflow",
          pathPattern: /\/Workflow\/GetAll$/,
        });
      });

      await test.step("Step 1: v0 file → Review shows New, the missing-secret warning and checklist; Cancel saves nothing (H4, H5, C4)", async () => {
        await openWorkflowList(page);
        const dialog = await openImportDialog(page);
        await chooseImportFile(dialog, `${names.a}.json`, fileA);
        await expectReview(dialog);

        const rows = dialog.getByTestId("workflow-import-row");
        await expect(rows).toHaveCount(1);
        await expect(rows.first()).toContainText(names.a);
        await expect(rows.first().getByText("New", { exact: true })).toBeVisible();
        await expect(rows.first().getByText(SECRET_MISSING_TEXT)).toBeVisible();
        await expect(
          dialog.getByTestId("import-secret-checklist").getByText(MISSING_SECRET, { exact: true }),
        ).toBeVisible();
        await screenshot("review-v0-file");

        await dialog.getByRole("button", { name: "Cancel" }).click();
        await expect(dialog).toBeHidden();
        expect(await workflowsNamed(api!, names.a), "Cancel created nothing").toEqual([]);
      });

      await test.step("Step 2: Import → disabled until the answer, Import started, then the new workflow in the list (H6, H7)", async () => {
        const dialog = await openImportDialog(page);
        await chooseImportFile(dialog, `${names.a}.json`, fileA);
        await expectReview(dialog);

        // Hold the apply answer for a moment so the disabled button can be seen (the request still reaches dev).
        let release: () => void = () => {};
        const held = new Promise<void>((resolve) => (release = resolve));
        const hold = async (route: Route) => {
          await held;
          await route.continue();
        };
        await page.route(/\/Workflow\/ImportApply$/, hold);
        const importButton = dialog.getByRole("button", { name: "Import", exact: true });
        // The console keeps one toast at a time (use-toast TOAST_LIMIT 1) and a fast job's "Your import finished"
        // replaces "Import started" within about half a second (diag-sched-import-r1), so record it from the click on.
        const importStarted = await recordToast(page, "Import started");
        const applying = applyImport(page, dialog);
        await expect(importButton).toBeDisabled();
        release();
        const { api: fromApply } = await applying;
        await page.unroute(/\/Workflow\/ImportApply$/, hold);
        await expect
          .poll(importStarted, { message: "the Import started toast was shown" })
          .toBe(true);

        const finishedToast = expectFinishedToastOrBlocked(
          page,
          "Your import finished",
          testInfo,
          JOB_WAIT,
        );
        const newId = await waitForImportedWorkflow(fromApply, names.a);
        await finishedToast;

        const stored = await getWorkflow(api!, newId);
        expect(stored.isPublished, "imported unpublished").toBeFalsy();
        expect(stored.description ?? "", "v0 file: empty description").toBe("");

        workflowA = {
          name: names.a,
          url: `${sharedProjectBase()}/workflow/${newId}`,
          workflowId: newId,
        };
        created.push(workflowA);
        await page.goto(workflowA.url, { waitUntil: "domcontentloaded" });
        await expect(editor.editorTab).toBeVisible({ timeout: 30_000 });
      });

      await test.step("Step 3: editor Export → Export started → the export ready toast (H1, H2)", async () => {
        await editor.editorTab.click();
        await editor.openHeaderMenu();
        const started = page.waitForResponse(isPost(/\/Workflow\/Export$/), { timeout: 60_000 });
        await page.getByRole("menuitem", { name: "Export" }).click();
        const response = await started;
        expect(response.status(), "Workflow/Export").toBe(200);
        const body = (await response.json()) as {
          exportId: string;
          status: string;
          itemCount: number;
        };
        expect(body).toMatchObject({ status: "Queued", itemCount: 1 });
        await expect(page.getByText("Export started", { exact: true }).first()).toBeVisible();
        await expectFinishedToastOrBlocked(page, "Your export is ready", testInfo, JOB_WAIT);
      });

      await test.step("Step 4: select two workflows in the list → Export selected (2) → Export started (H13)", async () => {
        created.push(await importWorkflowFile(page, transferWorkflowFile(names.b)));

        await openWorkflowList(page);
        await list.searchBy(prefix);
        // Selection is per search (workflows.tsx selectionScope): a click before the debounced search reaches the URL
        // is dropped when it does (targeted-r2: "Export selected (0)"). Wait for the filtered list: the header + A + B.
        await expect(page).toHaveURL(new RegExp(`[?&]search=${prefix}(&|$)`), { timeout: 15_000 });
        await waitForRowsLoaded(page);
        await expect(page.getByRole("row")).toHaveCount(3, { timeout: 30_000 });
        await expect(rowNamed(page, names.a)).toHaveCount(1, { timeout: 30_000 });
        await expect(rowNamed(page, names.b)).toHaveCount(1);
        for (const name of [names.a, names.b]) {
          await rowNamed(page, name).getByRole("checkbox", { name: "Select row" }).click();
        }
        await screenshot("list-two-rows-selected");

        const started = page.waitForResponse(isPost(/\/Workflow\/Export$/), { timeout: 60_000 });
        await page.getByRole("button", { name: "Export selected (2)" }).click();
        const response = await started;
        expect(response.status(), "Workflow/Export").toBe(200);
        const body = (await response.json()) as { exportId: string; itemCount: number };
        expect(body.itemCount).toBe(2);
        const request = JSON.parse(response.request().postData() ?? "{}") as {
          workflowIds?: string[];
        };
        expect(request.workflowIds?.sort()).toEqual(created.map((w) => w.workflowId).sort());
        await expect(page.getByText("Export started", { exact: true }).first()).toBeVisible();
      });

      await test.step("Step 5: import the step 1 file again → one row with the same-name hint → a second workflow with a new id (H3)", async () => {
        await openWorkflowList(page);
        const dialog = await openImportDialog(page);
        await chooseImportFile(dialog, `${names.a}.json`, fileA);
        await expectReview(dialog);
        const rows = dialog.getByTestId("workflow-import-row");
        await expect(rows).toHaveCount(1);
        await expect(rows.first()).toContainText(/already have this name/);

        const { api: fromApply } = await applyImport(page, dialog);
        const newId = await waitForImportedWorkflow(fromApply, names.a, [workflowA!.workflowId]);
        created.push({
          name: names.a,
          url: workflowA!.url.replace(workflowA!.workflowId, newId),
          workflowId: newId,
        });
      });

      await test.step("Step 6: another feature's file → the wrong-format message, no Review (C9)", async () => {
        const dialog = await openImportDialog(page);
        await chooseImportFile(dialog, "schedules.json", wrongFormatFile());
        await expect(dialog.getByText(WRONG_FORMAT_TEXT)).toBeVisible({ timeout: 30_000 });
        await expect(dialog.getByTestId("workflow-import-review")).toHaveCount(0);
        await screenshot("choose-file-read-error");
        await dialog.getByRole("button", { name: "Cancel" }).click();
        await expect(dialog).toBeHidden();
      });

      await test.step("Step 7: Workflow/Import answers PREVIEW_REQUIRED; Export {} answers WORKFLOW_EXPORT_SELECTION_INVALID (C6)", async () => {
        const legacy = await api!.post("/api/logic/Workflow/Import", { fileId: "x" });
        expect(legacy.status()).toBe(400);
        expect(await legacy.text()).toContain("PREVIEW_REQUIRED");

        const empty = await api!.post("/api/logic/Workflow/Export", {});
        expect(empty.status()).toBe(400);
        expect(((await empty.json()) as { code?: string }).code).toBe(
          "WORKFLOW_EXPORT_SELECTION_INVALID",
        );
      });
    } catch (error) {
      primaryFailure = true;
      throw error;
    } finally {
      await test.step("Step 8: [Cleanup] delete every workflow this spec created", async () => {
        const problems: string[] = [];
        const attempt = async (what: string, run: () => Promise<unknown>) => {
          try {
            await run();
          } catch (cleanupError) {
            problems.push(`${what}: ${String(cleanupError)}`);
          }
        };
        for (const workflow of created) {
          await attempt(`delete ${workflow.workflowId}`, () => deleteWorkflowAt(page, workflow));
        }
        if (created.length === 0) {
          // An import that ran but failed before step 2 recorded it: delete by the ids GetAll reports for the exact
          // name (r1-full-baseline: the list-menu path never finished and left the workflow behind).
          await attempt(`delete ${names.a}`, async () => {
            if (!api) return deleteWorkflowNamed(page, names.a);
            for (const { itemId } of await workflowsNamed(api, names.a)) {
              await deleteWorkflowAt(page, {
                name: names.a,
                workflowId: itemId,
                url: `${sharedProjectBase()}/workflow/${itemId}`,
              });
            }
          });
        }
        if (problems.length > 0 && !primaryFailure) {
          throw new Error(`Cleanup failed:\n${problems.join("\n")}`);
        }
      });
    }
  });
});

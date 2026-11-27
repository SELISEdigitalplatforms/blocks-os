import { test, expect } from "../../support/test-base";
import {
  REST_ENTITY,
  REST_NODE_NAMES,
  dataActionRestWorkflowFile,
  ensureRestEntitySchema,
} from "../../support/data-action-rest-fixtures";
import {
  deleteWorkflowAt,
  deleteWorkflowNamed,
  importWorkflowFile,
  type ImportedWorkflow,
} from "../../support/workflow-import";
import { NodeInspectorPage, WorkflowEditorPage } from "../../po";

/**
 * Data Action REST mode on dev — blocks-os-net-react#47 §10 (spec "Data Action node: REST mode").
 *
 * One Execute Step on "REST empty where" runs Seed → REST insert → get → list → soft delete → empty where
 * as the signed-in user (no trigger: StepExecuteWithoutTriggerAsync), so Blocks Authentication has the
 * run's delegated token. Then the inspector form and the guide are checked.
 *
 * Drift after the #47 merge (c57e59d8), named per criterion below: 318ee82c ("Refactor Data Action node to
 * enhance GraphQL and REST handling", merged in ea2cdb16) replaced the Mode options "Raw Query (GraphQL)" /
 * "REST API" / "Guided (legacy)" with "GraphQL" / "REST API" (Guided is GraphQL with Raw Query Mode off), and
 * 9fb99a52 ("drop path warnings from the Data Action REST path field", merged in 37aee96f) removed the
 * client-side path check (C2). The steps assert dev's current behaviour for H1, H12, C1 and C2 and say so.
 */

type OutputRow = Record<string, unknown>;

test.describe("workflow — Data Action REST mode (blocks-os-net-react#47)", () => {
  test("§10 steps 1–7: REST insert, get, list, soft delete, empty where; form, guide, library", async ({
    page,
  }, testInfo) => {
    test.setTimeout(10 * 60_000);

    const editor = new WorkflowEditorPage(page);
    const inspector = new NodeInspectorPage(page);
    const stamp = Date.now();
    const name = `E2E Data REST ${stamp}`;
    const seedTitle = `e2e-rest-${stamp}`;
    let imported: ImportedWorkflow | undefined;
    let primaryFailure = false;

    const openNode = async (node: string) => {
      await inspector.closeIfOpen();
      await editor.clickCanvasNode(node);
      await inspector.expectOpenFor(node);
    };

    /** Rows the node output on the run shown in the editor (its last Execute Step). */
    const outputOf = async (node: string): Promise<OutputRow[]> => {
      await openNode(node);
      let rows: OutputRow[] = [];
      await expect
        .poll(
          async () => {
            rows = (await inspector.readOutputRows()) as OutputRow[];
            return rows.length;
          },
          { timeout: 30_000, message: `${node} shows its output` },
        )
        .toBeGreaterThan(0);
      await testInfo.attach(`${node}-output.json`, {
        body: JSON.stringify(rows, null, 2),
        contentType: "application/json",
      });
      return rows;
    };

    const modeSelect = () => inspector.dialog.locator("#dataMode");

    /** Open the Mode select, read its option labels, close it again. */
    const modeOptions = async (): Promise<string[]> => {
      await modeSelect().click();
      const listbox = page.getByRole("listbox");
      await expect(listbox).toBeVisible();
      const labels = (await listbox.getByRole("option").allInnerTexts()).map((label) =>
        label.trim(),
      );
      await page.keyboard.press("Escape");
      await expect(listbox).toBeHidden();
      return labels;
    };

    try {
      await test.step("[Setup] Fixture 1: entity schema E2eRestNode (Title) exists and its REST list answers 200", async () => {
        await ensureRestEntitySchema(page);
      });

      imported =
        await test.step("[Setup] Fixture 2: import the REST chain and the Guided legacy node", async () => {
          const workflow = await importWorkflowFile(
            page,
            dataActionRestWorkflowFile(name, seedTitle),
          );
          for (const node of Object.values(REST_NODE_NAMES))
            await expect(editor.canvasNode(node)).toBeVisible();
          return workflow;
        });

      await test.step("Step 1: Execute Step on REST empty where runs nodes 1–6 as the signed-in user", async () => {
        await openNode(REST_NODE_NAMES.emptyWhere);
        const stepRun = page.waitForResponse(
          (response) =>
            /\/Workflow\/StepExecute/i.test(response.url()) &&
            response.request().method() === "POST",
          { timeout: 120_000 },
        );
        await inspector.dialog.getByRole("button", { name: "Execute Step" }).click();
        const response = await stepRun;
        expect(response.ok(), `StepExecute answered HTTP ${response.status()}`).toBeTruthy();
        await expect
          .poll(async () => (await inspector.readOutputRows()).length, {
            timeout: 90_000,
            message: "REST empty where shows its output",
          })
          .toBeGreaterThan(0);
      });

      let insertedId = "";
      await test.step("Step 2: REST insert — one row, acknowledged, itemId (H6, H7, H8, H11)", async () => {
        const rows = await outputOf(REST_NODE_NAMES.insert);
        expect(rows).toHaveLength(1);
        expect(rows[0]).toMatchObject({ acknowledged: true });
        insertedId = String(rows[0].itemId ?? "");
        expect(insertedId, "insert answers a non-empty itemId").not.toBe("");
      });

      await test.step("Step 2: REST get — one row with the seed Title and that ItemId (H9, H16)", async () => {
        const rows = await outputOf(REST_NODE_NAMES.get);
        expect.soft(rows).toHaveLength(1);
        expect.soft(rows[0]).toMatchObject({ Title: seedTitle, ItemId: insertedId });
      });

      await test.step("Step 2: REST list — ONE row with items, pageNo 1, pageSize 5, no previous page (H7, D5)", async () => {
        const rows = await outputOf(REST_NODE_NAMES.list);
        expect.soft(rows, "a list is one item, not one per record").toHaveLength(1);
        expect.soft(Array.isArray(rows[0]?.items), "the row holds an items array").toBe(true);
        expect.soft(rows[0]).toMatchObject({ pageNo: 1, pageSize: 5, hasPreviousPage: false });
      });

      await test.step("Step 2: REST soft delete — one row, acknowledged, the inserted itemId (H9, H10)", async () => {
        const rows = await outputOf(REST_NODE_NAMES.softDelete);
        expect.soft(rows).toHaveLength(1);
        expect.soft(rows[0]).toMatchObject({ acknowledged: true, itemId: insertedId });
      });

      await test.step("Step 2: REST empty where — one error row (400 VALIDATION_ERROR), node completed (C5, D9)", async () => {
        const rows = await outputOf(REST_NODE_NAMES.emptyWhere);
        expect.soft(rows).toHaveLength(1);
        expect.soft(rows[0]).toMatchObject({ error: true, status: 400, code: "VALIDATION_ERROR" });
        expect
          .soft(String(rows[0]?.detail ?? ""))
          .toContain("A 'where' with at least one condition is required");
        // D4/C5: a gateway 4xx is an error item, the node itself returns Successful (no failed-run alert).
        await expect.soft(inspector.failedRunAlert).toHaveCount(0);
      });

      await test.step("Step 3: REST list form — Mode REST API, Method GET, no Body, Path, two parameter rows (H2, H3)", async () => {
        await openNode(REST_NODE_NAMES.list);
        await expect(modeSelect()).toContainText("REST API");
        await expect(inspector.dialog.locator("#restMethod")).toContainText("GET");
        await expect(inspector.dialog.locator('label[for="restBody"]')).toHaveCount(0);
        await expect(inspector.dialog.locator('label[for="rawQuery"]')).toHaveCount(0);
        // The input shows the stored path without its fixed leading "/" (rest-path-field.tsx).
        await expect(inspector.dialog.locator("#restPath")).toHaveValue(REST_ENTITY);
        await expect(inspector.dialog.locator('[id^="restQueryParams-key-"]')).toHaveCount(2);
      });

      await test.step("Step 4: a dot segment in Path (C2 — client check removed by drift 9fb99a52)", async () => {
        // C2 wanted an alert "The path has a . or .. segment. Remove it."; 9fb99a52 removed the inspector's
        // path check ("Whatever is typed is saved as it is"), and the server guard (C3, PATH_REFUSED) still
        // refuses it at run time. So the step checks dev's behaviour: no alert, the text is kept, then restored.
        const path = inspector.dialog.locator("#restPath");
        await path.fill(`${REST_ENTITY}/../x`);
        await expect(path).toHaveValue(`${REST_ENTITY}/../x`);
        await expect(
          inspector.dialog.getByText("The path has a . or .. segment. Remove it."),
        ).toHaveCount(0);
        await path.fill(REST_ENTITY);
        await expect(path).toHaveValue(REST_ENTITY);
      });

      await test.step("Step 5: Guided legacy node — Mode options, then REST API (H12, C1 — as changed by drift 318ee82c)", async () => {
        await openNode(REST_NODE_NAMES.guidedLegacy);
        // Spec H12: Mode "Guided (legacy)" with three options. Since 318ee82c Guided is GraphQL with the Raw
        // Query Mode switch off, and the Mode select always offers GraphQL and REST API.
        await expect(modeSelect()).toContainText("GraphQL");
        await expect(inspector.dialog.getByRole("switch")).toHaveAttribute("aria-checked", "false");
        expect(await modeOptions()).toEqual(["GraphQL", "REST API"]);

        await modeSelect().click();
        await page.getByRole("option", { name: "REST API", exact: true }).click();
        await expect(modeSelect()).toContainText("REST API");
        await expect(inspector.dialog.locator("#restPath")).toBeVisible();

        // C1: reopened, the node still offers exactly the two modes (never Guided).
        await openNode(REST_NODE_NAMES.list);
        await openNode(REST_NODE_NAMES.guidedLegacy);
        await expect(modeSelect()).toContainText("REST API");
        expect(await modeOptions()).toEqual(["GraphQL", "REST API"]);
      });

      await test.step("Step 6: the guide names the run's delegated token, not the caller's own token (H13)", async () => {
        await inspector.guideButton.click();
        await expect(inspector.guidePanelHeading).toBeVisible();
        // node-guide-panel.tsx: the h3 sits in the header row; the guide body is the panel around both.
        const guide = inspector.guidePanelHeading.locator("xpath=../..");
        await expect(guide).toContainText("the run's delegated token");
        await expect(guide).toContainText("an item fails if the run has no delegated token");
        await expect(guide).not.toContainText("caller's own token");
        await inspector.hideGuideButton.click();
      });

      await test.step("Step 7: a Data Action from the node library starts on GraphQL with two modes (H1 — drift 318ee82c)", async () => {
        await inspector.closeIfOpen();
        await editor.openLibraryFromControls();
        await editor.nodeLibrarySearchBox.fill("Data Action");
        await editor.libraryEntry("Data Action").click();
        // node-library-panel.tsx names a node `${defaultName}${count + 1}` when nodes of its type exist: the
        // fixture has six Data Action nodes, so the new one is "Data Action7".
        const added = "Data Action7";
        await expect(editor.nodeLibrarySheet).toBeHidden();
        await expect(editor.canvasNode(added)).toHaveCount(1);
        await openNode(added);
        // Spec H1: Mode "Raw Query (GraphQL)"; since 318ee82c the label is "GraphQL" (Raw Query Mode on).
        await expect(modeSelect()).toContainText("GraphQL");
        await expect(inspector.dialog.getByRole("switch")).toHaveAttribute("aria-checked", "true");
        await expect(inspector.dialog.locator('label[for="rawQuery"]')).toBeVisible();
        expect(await modeOptions()).toEqual(["GraphQL", "REST API"]);
      });
    } catch (error) {
      primaryFailure = true;
      throw error;
    } finally {
      await test.step("[Cleanup] Delete the workflow (the schema is kept, the record was soft-deleted)", async () => {
        try {
          await inspector.closeIfOpen();
          if (imported) await deleteWorkflowAt(page, imported);
          else await deleteWorkflowNamed(page, name);
        } catch (cleanupError) {
          if (!primaryFailure) throw cleanupError;
          console.warn(`[cleanup] could not delete "${name}": ${String(cleanupError)}`);
        }
      });
    }
  });
});

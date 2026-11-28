import path from "path";
import { expect, type Request } from "@playwright/test";
import { test } from "../../support/test-base";
import { openEnvironment } from "../../support/navigation";
import { openDataGateway, selectSchema } from "../../support/open-data-gateway";
import { exportViaConsole, pathEndsWith } from "../../support/schema-exchange";
import { addStringField, createSchema, deleteSchemas, toasts } from "../../support/schema-helpers";
import { ImportSchemaModal } from "../../components/ImportSchemaModal";

/**
 * #100 (schema import review dialog) §10 steps 1-6. Steps 2-5 run on one review dialog; step 6 on a
 * fresh review of the same file.
 */

const ts = Date.now();
const createdSchemas: string[] = [];

test.describe("feature: schema import review dialog (#100)", () => {
  test.setTimeout(480_000);

  test.afterEach(async ({ page }) => {
    await deleteSchemas(page, createdSchemas.splice(0));
  });

  test("review shows Unchanged and Changed rows, refreshes a stale review, imports and reports Updated (#100 §10 steps 1-6)", async ({
    page,
  }) => {
    // Recovers an expired suite session (fix-r5: a late test landed on /login) before the first step.
    await openEnvironment(page);
    const name = `E2eRevA_${ts}`;
    const extra = `extra_${ts}`;
    const extra2 = `extra2_${ts}`;
    const filePath = path.join(test.info().outputDir, "export.json");
    const modal = new ImportSchemaModal(page);
    const dialog = modal.getDialog();

    await test.step("#100 step 1: create E2eRevA (field code) and export it", async () => {
      createdSchemas.push(name);
      await createSchema(page, name);
      await addStringField(page, "code");
      await openDataGateway(page);
      // Selected (only E2eRevA) instead of the modal's default "All schemas": the shared project
      // holds other schemas, and steps 4 and 5 expect the button to read "Import 1 schema".
      const { file } = await exportViaConsole(page, filePath, { names: [name] });
      expect((file.Schemas as Array<{ SchemaName: string }>).map((s) => s.SchemaName)).toEqual([
        name,
      ]);
    });

    await test.step("#100 step 2: Import -> file -> Review changes -> E2eRevA is Unchanged (H1, H2, H4)", async () => {
      await modal.open();
      await modal.chooseAndReview(filePath);
      await modal.expectRowStatus(name, "Unchanged");
      await expect(modal.getRowCheckbox(name)).toBeChecked();
      await modal.close();
    });

    await test.step("#100 step 3: add field extra; the same file -> Changed; Fields shows extra removed with its current value (H3)", async () => {
      expect(await selectSchema(page, name)).toBe(true);
      await addStringField(page, extra);
      await modal.open();
      await modal.chooseAndReview(filePath);
      await modal.expectRowStatus(name, "Changed");
      await modal.getShowChangesButton(name).click();
      const fields = dialog.getByTestId("import-review-group-fields");
      await expect(fields).toBeVisible({ timeout: 15_000 });
      const change = fields
        .getByTestId("import-review-change")
        .filter({ hasText: `Field ${extra}` });
      await expect(change).toHaveCount(1);
      await expect(change).toContainText("Removed");
      // The removed field's current value ("Mine (here now)") with its readable lines.
      await expect(change).toContainText("Mine (here now)");
      await expect(change).toContainText(extra);
    });

    await test.step("#100 step 4: another tab adds extra2; Import -> 'changed after your review' toast and the review refreshes (C3)", async () => {
      const other = await page.context().newPage();
      try {
        await other.setViewportSize({ width: 1440, height: 900 });
        expect(await selectSchema(other, name)).toBe(true);
        await addStringField(other, extra2);
      } finally {
        await other.close();
      }
      const previews: Request[] = [];
      const onRequest = (r: Request) => {
        if (r.method() === "POST" && pathEndsWith(r.url(), "/schema-exchange/import/preview"))
          previews.push(r);
      };
      page.on("request", onRequest);
      await expect(modal.getImportButton()).toHaveText("Import 1 schema");
      await modal.importSelected();
      await expect(
        toasts(page).filter({ hasText: "The schemas changed after your review" }),
      ).toBeVisible({ timeout: 30_000 });
      await expect.poll(() => previews.length, { timeout: 30_000 }).toBeGreaterThanOrEqual(1);
      page.off("request", onRequest);
      // Still on the review, now with both added fields as removals.
      await modal.expectRowStatus(name, "Changed");
      await expect(modal.getImportButton()).toBeEnabled({ timeout: 30_000 });
    });

    await test.step("#100 step 5: Import -> Done lists E2eRevA under Updated (H6, H7); extra and extra2 are gone", async () => {
      await modal.importSelected();
      await expect(modal.getResultGroup("updated")).toContainText(name, { timeout: 90_000 });
      await modal.close();
      await page.reload({ waitUntil: "domcontentloaded" });
      expect(await selectSchema(page, name)).toBe(true);
      const table = page.locator("table:visible");
      await expect(table.getByTitle("code", { exact: true }).first()).toBeVisible({
        timeout: 30_000,
      });
      await expect(table.getByTitle(extra, { exact: true })).toHaveCount(0);
      await expect(table.getByTitle(extra2, { exact: true })).toHaveCount(0);
    });

    await test.step("#100 step 6: untick every row -> Import disabled (C2)", async () => {
      await openDataGateway(page);
      await modal.open();
      await modal.chooseAndReview(filePath);
      const boxes = dialog.getByTestId("import-review-row").getByRole("checkbox");
      for (const box of await boxes.all()) {
        if (await box.isChecked()) await box.click();
      }
      await expect(modal.getImportButton()).toBeDisabled();
      await expect(modal.getImportButton()).toHaveText("Import 0 schemas");
      await modal.close();
    });
    // Cleanup: the afterEach deletes E2eRevA.
  });
});

import path from "path";
import { expect, type Page, type Request } from "@playwright/test";
import { test } from "../../support/test-base";
import { openEnvironment } from "../../support/navigation";
import { openDataGateway } from "../../support/open-data-gateway";
import { exportViaConsole, pathEndsWith } from "../../support/schema-exchange";
import {
  addStringField,
  createSchema,
  deleteSchemas,
  saveStructure,
  startNewProperty,
} from "../../support/schema-helpers";
import { ImportSchemaModal } from "../../components/ImportSchemaModal";
import { waitVisible } from "../../support/wait-visible";

/**
 * #98 (schema export modal: choose schemas, include options ticked) §10 steps 1-4, and #97 (export
 * v2 format) §10 step 2, automated from its reviewer action.
 */

const ts = Date.now();
const createdSchemas: string[] = [];

test.describe("feature: schema export modal and v2 file (#97, #98)", () => {
  test.setTimeout(480_000);

  test.afterEach(async ({ page }) => {
    await deleteSchemas(page, createdSchemas.splice(0));
  });

  /** Records the body of every export POST and aborts the file download (it can navigate away). */
  async function recordExports(page: Page) {
    const bodies: Record<string, unknown>[] = [];
    await page.route("**/schema-exchange/export", (route) => {
      bodies.push(route.request().postDataJSON() as Record<string, unknown>);
      return route.continue();
    });
    let files = 0;
    await page.route(/schema_export_/, (route) => {
      files++;
      return route.abort();
    });
    return {
      bodies,
      /**
       * Waits until the export's file download was attempted (and aborted), then reloads the Data
       * Gateway: the modal anchor-clicks the cross-origin file URL, and the aborted navigation leaves
       * a blank page (fix-r5 screenshot), so the next step starts from a fresh page.
       */
      settle: async (expected: number) => {
        await expect
          .poll(() => files, { timeout: 90_000, message: "export file download attempted" })
          .toBeGreaterThanOrEqual(expected);
        // The aborted navigation can land while this goto runs ("interrupted by another navigation
        // to chrome-error://", full-after-data): retry the reload until it sticks.
        await expect(async () => openDataGateway(page)).toPass({ timeout: 90_000 });
      },
    };
  }

  async function openExport(page: Page) {
    await page.getByRole("button", { name: "Export", exact: true }).first().click();
    const dialog = page.getByRole("dialog");
    await expect(dialog.getByRole("heading", { name: "Schemas", exact: true })).toBeVisible({
      timeout: 30_000,
    });
    return dialog;
  }

  test("export modal: All schemas by default, four options ticked, Selected with referenced schemas (#98 §10 steps 1-4)", async ({
    page,
  }) => {
    // Recovers an expired suite session (fix-r5: a late test landed on /login) before the first step.
    await openEnvironment(page);
    const child = `E2eExpChild_${ts}`;
    const parent = `E2eExpParent_${ts}`;
    await openDataGateway(page);
    const { bodies, settle } = await recordExports(page);

    await test.step("#98 step 1: All schemas checked (H1); Next -> four options checked (H2)", async () => {
      const dialog = await openExport(page);
      await expect(dialog.getByRole("radio", { name: "All schemas" })).toBeChecked();
      await expect(dialog.getByRole("radio", { name: "Selected schemas" })).not.toBeChecked();
      await dialog.getByRole("button", { name: "Next", exact: true }).click();
      await expect(dialog.getByRole("heading", { name: "Include", exact: true })).toBeVisible();
      for (const option of ["Schema", "Access Policies", "Validation Rules", "Indexes"]) {
        // The accessible name is the label plus its description ("Schema Structure and ...").
        await expect(
          dialog.getByRole("checkbox", { name: new RegExp(`^${option}\\b`) }),
        ).toBeChecked();
      }
      await expect(dialog.getByRole("checkbox", { name: "Select all" })).toBeChecked();

      // #98 step 2 (H3): Export sends exportOption 7 and no schemaNames.
      await dialog.getByRole("button", { name: "Select file type" }).click();
      await expect(dialog.getByRole("heading", { name: "File type", exact: true })).toBeVisible();
      await dialog.getByRole("button", { name: "Export", exact: true }).click();
      await expect.poll(() => bodies.length, { timeout: 30_000 }).toBe(1);
      expect(bodies[0].exportOption).toBe(7);
      expect(bodies[0]).not.toHaveProperty("schemaNames");
      await expect(dialog).toBeHidden({ timeout: 15_000 });
      await settle(1);
    });

    await test.step("#98 step 3 fixture: Child with one string field, Entity with a field of that type", async () => {
      // The entity references the child, so it is deleted first.
      createdSchemas.push(parent, child);
      await createSchema(page, child, "Child");
      await addStringField(page, `exp_child_field_${ts}`);
      await createSchema(page, parent);
      await startNewProperty(page, `exp_ref_${ts}`);
      const typeCombo = page
        .locator("table:visible")
        .getByRole("combobox")
        .filter({ hasText: /Select type|^String$/i })
        .last();
      await typeCombo.click();
      await expect(page.getByText("Child Types")).toBeVisible({ timeout: 10_000 });
      const search = page.getByPlaceholder("Search…");
      if (await waitVisible(search, 2_000)) await search.fill(child);
      await page.locator("[cmdk-item], [role='option']").filter({ hasText: child }).first().click();
      await saveStructure(page);
    });

    await test.step("#98 step 3: Selected, only the parent -> reference warning (H6); Add referenced schemas (H7); Export sends both, sorted (H5)", async () => {
      bodies.length = 0;
      const dialog = await openExport(page);
      await dialog.getByRole("radio", { name: "Selected schemas" }).click();
      const search = dialog.getByPlaceholder("Search schemas");
      await search.fill(parent);
      await dialog.getByRole("checkbox", { name: parent, exact: true }).check();
      const warning = dialog.getByText(`${parent} references ${child}`, { exact: true });
      await expect(warning).toBeVisible({ timeout: 15_000 });
      await dialog.getByRole("button", { name: "Add referenced schemas" }).click();
      await expect(warning).toBeHidden();
      await search.fill("");
      await expect(dialog.getByRole("checkbox", { name: parent, exact: true })).toBeChecked();
      await expect(dialog.getByRole("checkbox", { name: child, exact: true })).toBeChecked();
      await expect(dialog.getByText("2 selected", { exact: true })).toBeVisible();

      await dialog.getByRole("button", { name: "Next", exact: true }).click();
      await dialog.getByRole("button", { name: "Select file type" }).click();
      await dialog.getByRole("button", { name: "Export", exact: true }).click();
      await expect.poll(() => bodies.length, { timeout: 30_000 }).toBe(1);
      expect(bodies[0].schemaNames).toEqual([child, parent]);
      await expect(dialog).toBeHidden({ timeout: 15_000 });
      await settle(2);
    });

    await test.step("#98 step 4: Selected with none ticked -> Next disabled (C1); no match -> 'No schemas match' (C4)", async () => {
      const dialog = await openExport(page);
      await dialog.getByRole("radio", { name: "Selected schemas" }).click();
      await expect(dialog.getByText("0 selected", { exact: true })).toBeVisible({
        timeout: 15_000,
      });
      await expect(dialog.getByRole("button", { name: "Next", exact: true })).toBeDisabled();
      await dialog.getByPlaceholder("Search schemas").fill("zzzz-none");
      await expect(dialog.getByText("No schemas match", { exact: true })).toBeVisible();
      await page.keyboard.press("Escape");
      await expect(dialog).toBeHidden({ timeout: 10_000 });
    });
    // Cleanup (#98 §10): the afterEach deletes the parent first, then the child.
  });

  test("export writes a v2 file and re-importing it changes nothing (#97 §10 step 2: H5, C1, C2)", async ({
    page,
  }) => {
    // Recovers an expired suite session (fix-r5: a late test landed on /login) before the first step.
    await openEnvironment(page);
    const name = `E2eExpV2_${ts}`;
    createdSchemas.push(name);
    await createSchema(page, name);
    await addStringField(page, "code");
    await openDataGateway(page);

    let defaultFile = "";
    await test.step("#97 H5 with #98's defaults: the file is the v2 object; Options lists all four parts", async () => {
      defaultFile = path.join(test.info().outputDir, "export-default.json");
      const { file, request } = await exportViaConsole(page, defaultFile);
      expect(request.exportOption).toBe(7);
      expect(Array.isArray(file)).toBe(false);
      expect(file.Format).toBe("blocks.data.schema-export");
      expect(file.SchemaVersion).toBe(2);
      // #98 D2 ticks every include by default; Options start with Schema in the D4 order (#97 §6.2).
      expect(file.Options).toEqual(["Schema", "AccessPolicies", "ValidationRules", "Indexes"]);
      expect(typeof file.ContentHash).toBe("string");
      const names = (file.Schemas as Array<{ SchemaName: string }>).map((s) => s.SchemaName);
      expect(names).toContain(name);
    });

    await test.step("#97 §10 step 2 as written (Schema only, the client's default before #98): Options = ['Schema']", async () => {
      const { file, request } = await exportViaConsole(
        page,
        path.join(test.info().outputDir, "export-schema-only.json"),
        { schemaOnly: true },
      );
      expect(request.exportOption).toBe(0);
      expect(file.Format).toBe("blocks.data.schema-export");
      expect(file.SchemaVersion).toBe(2);
      expect(file.Options).toEqual(["Schema"]);
    });

    await test.step("#97 C2: re-importing the default export through Import: the schema is unchanged and the import finishes", async () => {
      const modal = new ImportSchemaModal(page);
      await modal.open();
      await modal.chooseAndReview(defaultFile);
      await modal.expectRowStatus(name, "Unchanged");
      // Nothing changed since the export: no row is new or changed.
      await expect(page.getByRole("dialog").getByTestId("import-review-summary")).toContainText(
        /: 0 new, 0 changed,/,
      );
      const applied: Request[] = [];
      const onRequest = (r: Request) => {
        if (r.method() === "POST" && pathEndsWith(r.url(), "/schema-exchange/import"))
          applied.push(r);
      };
      page.on("request", onRequest);
      await modal.importSelected();
      await expect(modal.getDialog().getByText("Import finished")).toBeVisible({ timeout: 90_000 });
      page.off("request", onRequest);
      expect(applied).toHaveLength(1);
      await expect(modal.getResultGroup("created")).toHaveCount(0);
      await expect(modal.getResultGroup("updated")).toHaveCount(0);
      await expect(modal.getResultGroup("unchanged")).toContainText(name);
      await modal.close();
    });
  });
});

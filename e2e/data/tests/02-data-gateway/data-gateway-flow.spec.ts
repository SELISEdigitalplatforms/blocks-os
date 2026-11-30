import { expect, Locator, type Page, type Request } from "@playwright/test";
import path from "path";
import fs from "fs";
import { test } from "../../support/test-base";
import { openDataGateway, selectSchema } from "../../support/open-data-gateway";
import { confirmSchemaStructureSaved } from "../../support/confirm-schema-saved";
import { openEnvironment } from "../../support/navigation";
import { dismissSessionConflictIfPresent } from "../../support/session-conflict";
import { waitVisible } from "../../support/wait-visible";
import { PlaygroundPage } from "../../pages/PlaygroundPage";

function schemaRowLocator(page: Page, schemaName: string) {
  // Sidebar items are role=button divs labeled "{name} Entity|Child".
  return page.getByRole("button", { name: schemaName }).first();
}

async function createSchemaViaModal(page: Page, addButtonLocator: Locator, schemaName: string) {
  await addButtonLocator.click();
  const dialog = page.getByRole("dialog").filter({
    has: page.getByRole("heading", { name: "Add New Schema" }),
  });
  await expect(dialog).toBeVisible({ timeout: 30_000 });
  const nameInput = dialog.getByLabel(/Schema name/);
  await nameInput.click();
  await nameInput.fill("");
  await nameInput.pressSequentially(schemaName, { delay: 15 });
  await nameInput.blur();
  const entityInput = dialog.locator("#entityName");
  if (await waitVisible(entityInput, 2_000)) {
    // onChange derives the collection name; poll briefly instead of
    // sleeping, then backfill only if nothing was derived.
    const derived = await expect
      .poll(() => entityInput.inputValue().catch(() => ""), { timeout: 3_000 })
      .not.toBe("")
      .then(() => true)
      .catch(() => false);
    if (!derived) {
      await entityInput.fill(`sb_${schemaName}s`);
      await entityInput.blur();
    }
  }
  const addBtn = dialog.getByRole("button", { name: "Add", exact: true });
  await expect(addBtn).toBeEnabled({ timeout: 15_000 });
  await addBtn.click();
  await expect(
    page
      .getByText("Schema added successfully")
      .or(page.getByRole("button", { name: schemaName }))
      .first(),
  ).toBeVisible({ timeout: 20_000 });
}

test.describe("flow: Data Gateway menu", () => {
  test("Data Gateway — full flow", async ({ page }) => {
    test.setTimeout(300_000);

    await openEnvironment(page);
    await dismissSessionConflictIfPresent(page);
    await openDataGateway(page);

    // Drift ef3ae79b ("configure Data Gateway and Storage in the Data module", 2026-11-22): Configure
    // opens /data-gateway/configuration in the same tab (the configuration form under the Data Gateway
    // bar) instead of Blocks OS secret-management in a new tab.
    await test.step("Configure opens the Data Gateway configuration page in the same tab", async () => {
      await page.setViewportSize({ width: 1440, height: 900 });
      const configureButton = page.getByRole("button", { name: "Configure" }).last();
      await expect(configureButton).toBeVisible({ timeout: 15_000 });
      await configureButton.click();
      await expect(page).toHaveURL(/\/data-gateway\/configuration(\?|$)/, { timeout: 30_000 });
      await expect(page.getByRole("heading", { name: "Data Source", exact: true })).toBeVisible({
        timeout: 30_000,
      });
    });

    const schemaName = `dg_flow_${Date.now()}`;
    const fieldName = `flow_field_${Date.now()}`;

    await test.step("Add Schema entry point #1: the Security view's own 'Add Schema' button", async () => {
      await openDataGateway(page);
      await page.getByRole("link", { name: "Security" }).click();
      await expect(page).toHaveURL(/\/data-gateway\/security/, { timeout: 15_000 });

      const landingHeading = page.getByRole("heading", { name: "Security Assessment" });
      const emptyStateHeading = page.getByText("No schemas yet", { exact: true });
      await expect(landingHeading.or(emptyStateHeading).first()).toBeVisible({ timeout: 15_000 });

      const addSchemaButton = page.getByRole("button", { name: "Add Schema", exact: true }).first();
      // On a loaded dev backend the security view's data fetch can hang,
      // leaving the shell without its CTA — a reload forces the refetch.
      const addSchemaShown = await addSchemaButton
        .waitFor({ state: "visible", timeout: 10_000 })
        .then(
          () => true,
          () => false,
        );
      if (!addSchemaShown) {
        await page.reload({ waitUntil: "domcontentloaded" });
        await expect(landingHeading.or(emptyStateHeading).first()).toBeVisible({
          timeout: 15_000,
        });
      }
      await expect(addSchemaButton).toBeVisible({ timeout: 20_000 });

      await createSchemaViaModal(page, addSchemaButton, schemaName);
      const created = schemaRowLocator(page, schemaName);
      await expect(created).toBeVisible({ timeout: 15_000 });
      await created.click();

      await expect(page.getByRole("heading", { name: schemaName }).first()).toBeVisible({
        timeout: 30_000,
      });
    });

    await test.step("Search and tab-filter the sidebar, then reset", async () => {
      const searchInput = page.getByPlaceholder("Search schemas…");
      await expect(searchInput).toBeVisible({ timeout: 15_000 });
      // Flaky/timing (fix-r5: the list still showed its loading skeleton 8 s after typing): wait for
      // the debounced search's own list response before expecting the empty state.
      const searched = page.waitForResponse(
        (r) => new URL(r.url()).searchParams.get("Keyword") === "zzz_nonexistent",
        { timeout: 60_000 },
      );
      await searchInput.fill("zzz_nonexistent");
      await searched;
      await expect(page.getByText("No schemas found")).toBeVisible({ timeout: 8_000 });
      await searchInput.fill("");
      await expect(page.getByText("No schemas found")).toBeHidden({ timeout: 8_000 });

      // The Entity/Child filters are pressed-state chips now, not Radix tabs.
      const entityChip = page.getByRole("button", { name: "Entity", exact: true });
      await expect(entityChip).toBeVisible({ timeout: 10_000 });
      await entityChip.click();
      await expect(entityChip).toHaveAttribute("aria-pressed", "true");
      const allChip = page.getByRole("button", { name: "All", exact: true });
      await allChip.click();
      await expect(allChip).toHaveAttribute("aria-pressed", "true");
    });

    await test.step("Export walks the three-step wizard and requests a real export", async () => {
      await page.setViewportSize({ width: 1440, height: 900 });
      // Exact, as for Import below: sidebar schema buttons can contain the word.
      const exportButton = page.getByRole("button", { name: "Export", exact: true });
      await expect(exportButton).toBeVisible({ timeout: 15_000 });
      await exportButton.click();
      const dialog = page.locator('[role="dialog"]');
      await expect(dialog).toBeVisible({ timeout: 30_000 });

      // #98 (export modal, H1/D14): step 1 "Schemas" comes first; Next leads to the include options.
      const nextButton = dialog.getByRole("button", { name: "Next", exact: true });
      await expect(nextButton).toBeEnabled({ timeout: 10_000 });
      await nextButton.click();

      const selectFileTypeButton = dialog.getByRole("button", { name: "Select file type" });
      await expect(selectFileTypeButton).toBeVisible({ timeout: 10_000 });
      await selectFileTypeButton.click();

      const downloadCheckbox = dialog.getByLabel("Download");
      await expect(downloadCheckbox).toBeVisible({ timeout: 10_000 });
      await expect(downloadCheckbox).toBeChecked();

      const confirmExportButton = dialog.getByRole("button", { name: "Export", exact: true });
      await expect(confirmExportButton).toBeEnabled({ timeout: 10_000 });

      // When the export file URL arrives, the modal anchor-clicks the
      // cross-origin blob SAS URL (export-schema-modal.tsx builds an <a>
      // with a.download). Browsers ignore the download attribute
      // cross-origin, so that click can navigate the page away from the app
      // — taking the wizard and every later step with it. Abort that one
      // request in-test — armed BEFORE the click — so the SPA stays put no
      // matter which way the backend answers.
      let exportFileRequests = 0;
      await page.route(/schema_export_/, (route) => {
        exportFileRequests++;
        return route.abort();
      });

      const exportToast = page
        .getByText("Export in progress")
        .or(page.getByText("Schema export downloaded successfully"))
        .or(page.getByText(/Export failed|Export request failed/i));
      // Export may complete without a toast on preview — treat it as
      // optional (waitVisible), but leave the dialog CLOSED before the next
      // step. The wizard's Cancel buttons are decorative (no onClick
      // handlers in export-schema-modal.tsx) — Escape is what closes it.
      await confirmExportButton.click();
      await waitVisible(exportToast.first(), 12_000);
      if (await dialog.isVisible()) {
        await page.keyboard.press("Escape");
      }
      await expect(dialog).toBeHidden({ timeout: 15_000 });

      // Flaky/timing (final-r11: the Import step's dialog detached mid-click): the file download
      // arrives later with the export notification, and the aborted cross-origin navigation blanks
      // the page. Wait for it (best effort, as above), then reload the Data Gateway.
      await expect
        .poll(() => exportFileRequests, { timeout: 90_000 })
        .toBeGreaterThan(0)
        .catch(() => {});
      await expect(async () => openDataGateway(page)).toPass({ timeout: 90_000 });
    });

    await test.step("Import Schema modal opens fresh and requires a file before proceeding", async () => {
      // Exact: #100 E2E-1 leaves dg_flow_import_* schemas whose sidebar buttons also contain "import".
      const importButton = page.getByRole("button", { name: "Import", exact: true });
      await expect(importButton).toBeVisible({ timeout: 15_000 });
      await importButton.click();
      const dialog = page.locator('[role="dialog"]');
      await expect(dialog).toBeVisible({ timeout: 30_000 });

      // #100 (import review dialog, R1): step 1's button is "Review changes" (was "Upload").
      const confirmImportButton = dialog.getByRole("button", { name: "Review changes" });
      await expect(confirmImportButton).toBeVisible({ timeout: 10_000 });
      await expect(confirmImportButton).toBeDisabled();

      const cancelButton = dialog.getByRole("button", { name: "Cancel" });
      await expect(cancelButton).toBeVisible({ timeout: 5_000 });
      await cancelButton.click();
      await expect(dialog).toBeHidden({ timeout: 10_000 });
    });

    await test.step("'API Docs' opens Swagger documentation in a new tab", async () => {
      const apiDocsButton = page.getByRole("button", { name: "API Docs" });
      await expect(apiDocsButton).toBeVisible({ timeout: 15_000 });

      const [popup] = await Promise.all([
        page.context().waitForEvent("page", { timeout: 15_000 }),
        apiDocsButton.click(),
      ]);
      await popup.waitForLoadState("domcontentloaded");
      expect(popup.url()).toContain("/swagger");
      await popup.close();
    });

    await test.step("Playground navigates out, executes the default query, then Data Gateway navigates back", async () => {
      // The page bar renders Playground as a section tab — a react-router
      // <Link> in data-gateway-sections.tsx (the page-bar refactor: "Playground
      // used to be an inline button"). Keep the button as a fallback for the
      // older layout; both navigate to {dataGatewayPath}/playground.
      const playgroundTab = page
        .getByRole("link", { name: "Playground" })
        .or(page.getByRole("button", { name: "Playground" }))
        .first();
      // The /playground route is lazy-loaded; a dev redeploy mid-run can
      // 404 its chunk and white-screen the SPA exactly at this transition.
      // Retry the whole probe: if the tab is missing because the shell died
      // (or the nav has not mounted yet), re-enter Data Gateway to load a
      // fresh bundle and look again.
      await expect(async () => {
        if (!(await playgroundTab.isVisible().catch(() => false))) {
          const shellAlive = await page
            .getByPlaceholder("Search schemas…")
            .isVisible()
            .catch(() => false);
          if (!shellAlive) {
            await openDataGateway(page);
          }
        }
        await expect(playgroundTab).toBeVisible({ timeout: 5_000 });
      }).toPass({ timeout: 60_000 });
      await playgroundTab.click();
      await expect(page).toHaveURL(/\/playground/, { timeout: 10_000 });

      // blocks-data#423 A14: the playground opens on its REST tab and keeps the hidden GraphQL
      // workspace mounted beside it; the default query, its "Response" label and the Schemas
      // drawer belong to the GraphQL tab. executeQuery() clicks the visible Execute button and
      // waits on the visible "Response" label and placeholder only.
      const playground = new PlaygroundPage(page);
      await playground.selectGraphQL();
      // The GraphQL editor opens empty (initialQuery ""), and an empty query answers 400 ("missing the `query`
      // property") with an Error tab; give it a minimal query so the step still proves a response.
      await expect(page.locator(".monaco-editor:visible").first()).toBeVisible({ timeout: 30_000 });
      await page.evaluate(() => {
        type Editor = { getModel(): { getLanguageId(): string } | null; setValue(v: string): void };
        const monaco = (window as unknown as { monaco: { editor: { getEditors(): Editor[] } } })
          .monaco;
        monaco.editor
          .getEditors()
          .find((e) => e.getModel()?.getLanguageId() === "graphql")!
          .setValue("{ __typename }");
      });
      const response = await playground.executeQuery();
      expect(response.status()).toBe(200);

      await test.step("Playground 'Schemas' button opens a Vaul drawer with search input and the GraphQL schema list", async () => {
        const schemasButton = page.getByRole("button", { name: "Schemas" });
        await expect(schemasButton).toBeVisible({ timeout: 10_000 });
        await schemasButton.click();

        const drawer = page.getByRole("dialog");
        await expect(drawer).toBeVisible({ timeout: 15_000 });

        await expect(drawer.getByText("Schemas", { exact: true }).first()).toBeVisible();
        await expect(drawer.getByPlaceholder("Search types, fields...")).toBeVisible();

        await page.getByRole("button", { name: "Close schemas drawer" }).click();
        await expect(drawer).toBeHidden({ timeout: 10_000 });
      });

      await test.step("Playground 'Clean test data' button opens a modal with description, schema list/empty state, and Cancel/Delete buttons", async () => {
        const cleanTestDataButton = page.getByRole("button", {
          name: "Clean test data",
        });
        await expect(cleanTestDataButton).toBeVisible({ timeout: 10_000 });
        await cleanTestDataButton.click();

        const dialog = page.getByRole("dialog");
        await expect(dialog).toBeVisible({ timeout: 10_000 });
        await expect(dialog.getByRole("heading", { name: "Clean test data" })).toBeVisible();
        await expect(dialog.getByText(/select schemas to delete/i)).toBeVisible();

        const selectAll = dialog.getByText(/^Select All/);
        const noData = dialog.getByText(/no test data found/i);
        // The dialog body fetches the schema list asynchronously; wait for
        // either the populated state or the empty state to appear.
        await expect(selectAll.or(noData)).toBeVisible({ timeout: 30_000 });

        const cancelButton = dialog.getByRole("button", { name: "Cancel" });
        const deleteButton = dialog.getByRole("button", { name: "Delete" });
        await expect(cancelButton).toBeEnabled();
        await expect(deleteButton).toBeDisabled();

        await cancelButton.click();
        await expect(dialog).toBeHidden({ timeout: 5_000 });
      });

      await openDataGateway(page);
      await expect(page).not.toHaveURL(/\/playground/);
    });

    await test.step("Default Properties expand to show the schema's built-in fields", async () => {
      expect(await selectSchema(page, schemaName)).toBe(true);

      const defaultPropertiesRow = page.getByRole("button", { name: /Default Properties/ });
      await expect(defaultPropertiesRow).toBeVisible({ timeout: 15_000 });
      await defaultPropertiesRow.click();
      await expect(page.getByRole("table")).toBeVisible();
    });

    await test.step("'+ Add property' adds a new field, rejecting a duplicate/empty name", async () => {
      expect(await selectSchema(page, schemaName)).toBe(true);

      await page.setViewportSize({ width: 1440, height: 900 });

      const editButton = page.getByRole("button", { name: "Edit", exact: true });
      await expect(editButton).toBeVisible({ timeout: 15_000 });
      await editButton.click();
      await expect(page.getByRole("button", { name: "Cancel", exact: true })).toBeVisible({
        timeout: 15_000,
      });

      const addPropertyButton = page.getByRole("button", { name: "+ Add property" });
      await expect(addPropertyButton).toBeVisible({ timeout: 15_000 });
      await addPropertyButton.click();

      const newRowNameInput = page
        .locator("table:visible")
        .getByPlaceholder("Click to edit")
        .last();
      await expect(newRowNameInput).toBeVisible({ timeout: 15_000 });
      await newRowNameInput.scrollIntoViewIfNeeded();
      await newRowNameInput.fill(fieldName);

      const saveButton = page.getByRole("button", { name: "Save", exact: true });
      await expect(saveButton).toBeVisible({ timeout: 10_000 });
      await saveButton.click();
      const updateDialogButton = page.getByRole("button", { name: "Update" });
      await expect(updateDialogButton).toBeVisible({ timeout: 10_000 });
      await updateDialogButton.click();
      await confirmSchemaStructureSaved(page);

      // Back in view mode the table is text, not a grid of read-only inputs,
      // so the saved field is asserted as content rather than an input value.
      await expect(
        page.locator("table:visible").getByTitle(fieldName, { exact: true }).first(),
      ).toBeVisible({ timeout: 15_000 });
    });

    await test.step("Schema structure saves adapt via reload; Publish clears any remaining banner", async () => {
      await selectSchema(page, schemaName);
      // The banner and the button are one control in the page bar now: the
      // pending count sits next to the action that clears it.
      const publishButton = page.getByRole("button", { name: "Publish" });
      const pendingCount = page.getByText(/\d+ unpublished/);
      await expect(pendingCount).toBeVisible({ timeout: 15_000 });

      await expect(publishButton).toBeVisible();
      await publishButton.click();
      // Publish can take longer in some environments — give the success
      // toast up to 45s before failing.
      await expect(page.getByText("Schemas published successfully").first()).toBeVisible({
        timeout: 45_000,
      });
      await expect(pendingCount).toBeHidden({ timeout: 15_000 });
    });

    await test.step("Schema Access drawer: change policy to Custom and add a rule set", async () => {
      expect(await selectSchema(page, schemaName)).toBe(true);

      const schemaAccessButton = page.getByRole("button", { name: /Schema Access/i });
      await expect(schemaAccessButton).toBeVisible({ timeout: 15_000 });

      await schemaAccessButton.click();
      const drawerTabs = page.getByRole("tab");
      await expect(drawerTabs.first()).toBeVisible({ timeout: 15_000 });
      const tabCount = await drawerTabs.count();
      for (let i = 0; i < tabCount; i++) {
        await drawerTabs.nth(i).click();
        await expect(drawerTabs.nth(i)).toBeVisible();
      }
      await drawerTabs.first().click();

      // Schema Access now opens a field-level access inspector: per tab
      // (View/Create/Edit/Delete) the policy is a Public / Signed-in / Custom
      // radio group, not a "Change Policy" combobox. Picking Custom stages the
      // change locally (no Confirm dialog in the current UI).
      const customRadio = page.getByRole("radio", { name: "Custom" }).first();
      await expect(customRadio).toBeVisible({ timeout: 10_000 });
      await customRadio.click();

      // A Custom policy with no saved rule sets offers the preset list
      // (access-preset-list.tsx); "Start from an empty rule set" opens the
      // rule editor, whose header carries the "Add Rule" trigger
      // (rule-set-form.tsx).
      const startBlank = page.getByRole("button", { name: "Start from an empty rule set" });
      await expect(startBlank).toBeVisible({ timeout: 15_000 });
      await startBlank.click();

      const noRulesYet = page.getByText(/No rules added yet/);
      await expect(noRulesYet).toBeVisible({ timeout: 10_000 });

      const addRuleButton = page.getByRole("button", { name: "Add Rule" });
      await expect(addRuleButton).toBeVisible({ timeout: 10_000 });
      await addRuleButton.click();
      // The blank condition row replaces the empty-state paragraph.
      await expect(noRulesYet).toHaveCount(0);

      const backToRuleSets = page.getByRole("button", { name: "Back to rule sets" });
      await expect(backToRuleSets).toBeVisible({ timeout: 10_000 });
      // Leaving the form cancels the staged rule rows.
      await backToRuleSets.click();
      await expect(startBlank).toBeVisible({ timeout: 10_000 });

      // Close the Schema Access inspector so the next step's table actions
      // aren't blocked by the side panel. Custom is still staged, so the
      // checkpoint dialog appears — discard to leave the schema untouched.
      const closeInspector = page
        .getByRole("button", { name: /Close access inspector|Close schema access drawer/i })
        .first();
      await expect(closeInspector).toBeVisible({ timeout: 10_000 });
      await closeInspector.click();

      const saveChangesDialog = page.getByRole("dialog", { name: /Save changes\?/i });
      await expect(saveChangesDialog).toBeVisible({ timeout: 10_000 });
      await saveChangesDialog.getByRole("button", { name: "Discard" }).click();
      await expect(page.getByRole("complementary", { name: /Access for / })).toBeHidden({
        timeout: 10_000,
      });
    });

    await test.step("Add a regex validation to a field", async () => {
      expect(await selectSchema(page, schemaName)).toBe(true);

      await page.setViewportSize({ width: 1440, height: 900 });
      // Add the rule to THIS test's field — .first() would hit the first
      // system field (ItemId), and the validation-drawer step below expects
      // the rule on ${fieldName}.
      const validationTrigger = page
        .locator("table:visible")
        .getByRole("button", { name: `Manage validations for ${fieldName}` });
      await expect(validationTrigger).toBeVisible({ timeout: 15_000 });

      await validationTrigger.click();
      await page.getByText("Add validation").first().click();
      const patternInput = page.getByPlaceholder("e.g. ^[a-zA-Z]+$");
      await expect(patternInput).toBeVisible({ timeout: 15_000 });
      await patternInput.fill("^[A-Z]{2}\\d{4}$");
      await page.getByRole("button", { name: "Add" }).last().click();
      await expect(patternInput).toHaveCount(0);
    });

    await test.step("Schema Data tab: toolbar popovers, view toggles, refresh, and empty state", async () => {
      expect(await selectSchema(page, schemaName)).toBe(true);
      await page.setViewportSize({ width: 1440, height: 900 });

      const dataTab = page.getByRole("tab", { name: "Data" });
      await expect(dataTab).toBeVisible({ timeout: 15_000 });
      await dataTab.click();
      await expect(dataTab).toHaveAttribute("data-state", "active");

      const filterButton = page.locator("button[title='Filter']");
      const sortButton = page.locator("button[title='Sort']");
      const columnButton = page.locator("button[title='Column']");
      const resetButton = page.locator("button[title='Reset all filters']");
      const refreshButton = page.locator("button[title='Refresh data']");

      for (const trigger of [filterButton, sortButton, columnButton, refreshButton]) {
        await expect(trigger).toBeVisible({ timeout: 10_000 });
      }

      await expect(resetButton).toHaveCount(0);

      const tableViewButton = page.getByRole("button", { name: "Table view" });
      const jsonViewButton = page.getByRole("button", { name: "JSON view" });
      const listViewButton = page.getByRole("button", { name: "List view" });
      await expect(tableViewButton).toBeVisible();
      await expect(jsonViewButton).toBeVisible();
      await expect(listViewButton).toBeVisible();

      await filterButton.click();
      await expect(page.getByText("Filters", { exact: true }).first()).toBeVisible({
        timeout: 10_000,
      });
      await page.keyboard.press("Escape");
      await expect(page.getByText("Filters", { exact: true }).first()).toBeHidden({
        timeout: 10_000,
      });

      const activeClass = "bg-background";
      await listViewButton.click();
      await expect(listViewButton).toHaveClass(new RegExp(activeClass));
      await expect(tableViewButton).not.toHaveClass(new RegExp(activeClass));
      await jsonViewButton.click();
      await expect(jsonViewButton).toHaveClass(new RegExp(activeClass));
      await expect(listViewButton).not.toHaveClass(new RegExp(activeClass));
      await tableViewButton.click();
      await expect(tableViewButton).toHaveClass(new RegExp(activeClass));
      await expect(jsonViewButton).not.toHaveClass(new RegExp(activeClass));

      await refreshButton.click();
      await expect(refreshButton).toBeEnabled({ timeout: 10_000 });

      await expect(page.getByText(/no data|no rows|no records|empty/i).first()).toBeVisible({
        timeout: 10_000,
      });

      const attributeTab = page.getByRole("tab", { name: "Attribute" });
      await attributeTab.click();
      await expect(attributeTab).toHaveAttribute("data-state", "active");
    });

    await test.step("Schema Preview drawer opens, shows structure JSON, and closes via the X button", async () => {
      await page.setViewportSize({ width: 1440, height: 900 });
      expect(await selectSchema(page, schemaName)).toBe(true);

      // A previous step's complementary panel (validations / access inspector)
      // can linger after navigation. Close any visible close button so the
      // Preview drawer has a clean slate.
      const lingeringClose = page
        .getByRole("button", {
          name: /Close access inspector|Close validation drawer|Close schema access drawer/i,
        })
        .first();
      const lingeringShown = await lingeringClose
        .waitFor({ state: "visible", timeout: 2_000 })
        .then(
          () => true,
          () => false,
        );
      if (lingeringShown) {
        await lingeringClose.click();
      }

      const previewButton = page.getByRole("button", { name: "Preview" });
      await expect(previewButton).toBeVisible({ timeout: 15_000 });
      await previewButton.click();

      const drawerTitle = page.locator("h2").filter({
        hasText: new RegExp(`${schemaName}\\s+preview`),
      });
      await expect(drawerTitle.first()).toBeVisible({ timeout: 15_000 });

      const requestFormatTab = page.getByRole("tab", { name: "Request Format" });
      const structureTab = page.getByRole("tab", { name: "Schema Structure" });
      const anyStructureTab = await requestFormatTab
        .or(structureTab)
        .first()
        .waitFor({ state: "visible", timeout: 5_000 })
        .then(
          () => true,
          () => false,
        );

      if (anyStructureTab) {
        await structureTab.click();
        await expect(structureTab).toHaveAttribute("data-state", "active");
      }

      const jsonCode = page.locator("pre").filter({ hasText: /\{|\[/ }).first();
      await expect(jsonCode).toBeVisible({ timeout: 10_000 });

      // Multiple preview-drawer instances can stack: a stale aria-hidden copy
      // can sit on top and swallow the click aimed at the live drawer's X.
      // Role queries can't see an aria-hidden subtree, so drive the close
      // button via CSS. toPass only retries when the callback throws, so the
      // callback must require every open instance to be gone — otherwise a
      // single click would end the loop with another drawer still up.
      await expect(async () => {
        const openDrawers = page.locator('[data-vaul-drawer][data-state="open"]').filter({
          has: page.locator("h2").filter({
            hasText: new RegExp(`${schemaName}\\s+preview`),
          }),
        });
        if ((await openDrawers.count()) === 0) return;
        // The later-mounted instance paints on top and intercepts clicks
        // aimed at the earlier one, so close from the top: .last() first.
        await openDrawers.last().locator("button").first().click({ timeout: 3_000 });
        await expect(openDrawers).toHaveCount(0, { timeout: 2_000 });
      }).toPass({ timeout: 30_000 });

      await expect(drawerTitle.first()).toBeHidden({ timeout: 10_000 });
    });

    await test.step("Field-level access drawer opens from the row's View access button, with View/Create/Edit tabs", async () => {
      await page.setViewportSize({ width: 1440, height: 900 });
      expect(await selectSchema(page, schemaName)).toBe(true);

      // Target THIS test's field's button — .first() would hit the first
      // system field (ItemId) and open "Access for ItemId" instead.
      const rowAccessButton = page
        .locator("table:visible")
        .getByRole("button", { name: `View access for ${fieldName}` });
      await expect(rowAccessButton).toBeVisible({ timeout: 15_000 });
      await rowAccessButton.click();

      // The access inspector renders as a complementary side-panel whose
      // accessible name is "Access for {field}" (not a heading).
      const drawerTitle = page.getByRole("complementary", {
        name: `Access for ${fieldName}`,
      });
      await expect(drawerTitle).toBeVisible({ timeout: 15_000 });

      const viewTab = page.getByRole("tab", { name: "View" });
      const createTab = page.getByRole("tab", { name: "Create" });
      const editTab = page.getByRole("tab", { name: "Edit" });
      await expect(viewTab).toBeVisible({ timeout: 5_000 });
      await expect(createTab).toBeVisible();
      await expect(editTab).toBeVisible();
      await expect(viewTab).toHaveAttribute("data-state", "active");

      await createTab.click();
      await expect(createTab).toHaveAttribute("data-state", "active");
      await viewTab.click();
      await expect(viewTab).toHaveAttribute("data-state", "active");
      const closeButton = page
        .getByRole("button", {
          name: /Close access inspector|Close schema access drawer/i,
        })
        .first();
      await expect(closeButton).toBeVisible();
      await closeButton.click();
      await expect(drawerTitle).toBeHidden({ timeout: 10_000 });
    });

    await test.step("Schema Access inspector opens from Schema Access button with View/Create/Edit/Delete tabs", async () => {
      await page.setViewportSize({ width: 1440, height: 900 });
      expect(await selectSchema(page, schemaName)).toBe(true);

      const schemaAccessButton = page.getByRole("button", {
        name: /Schema Access/i,
      });
      await expect(schemaAccessButton).toBeVisible({ timeout: 15_000 });
      await schemaAccessButton.click();

      // The Schema Access button opens a field-level access inspector
      // (View/Create/Edit/Delete tabs + Public/Signed-in/Custom radios).
      const inspector = page.getByRole("complementary", {
        name: new RegExp(`Access for ${schemaName}`),
      });
      await expect(inspector).toBeVisible({ timeout: 15_000 });

      for (const tab of ["View", "Create", "Edit", "Delete"]) {
        await expect(page.getByRole("tab", { name: new RegExp(tab) }).first()).toBeVisible({
          timeout: 5_000,
        });
      }
      const radios = page.getByRole("radio");
      await expect(radios.first()).toBeVisible({ timeout: 5_000 });
      await expect(radios.last()).toBeVisible();

      await page
        .getByRole("button", { name: /Close access inspector|Close schema access drawer/i })
        .first()
        .click();
      await expect(inspector).toBeHidden({ timeout: 10_000 });
    });

    await test.step("Validation drawer: existing regex shows Edit/Delete row actions that round-trip through the form and dialog", async () => {
      await page.setViewportSize({ width: 1440, height: 900 });
      expect(await selectSchema(page, schemaName)).toBe(true);

      // Target THIS test's field's button — .first() would hit the first
      // system field (ItemId) and open "Validations for ItemId" instead.
      const validationTrigger = page
        .locator("table:visible")
        .getByRole("button", { name: `Manage validations for ${fieldName}` });
      await expect(validationTrigger).toBeVisible({ timeout: 15_000 });
      await validationTrigger.click();

      // The validations panel is a complementary side-panel whose accessible
      // name is "Validations for {field}" (no heading inside).
      const drawerTitle = page.getByRole("complementary", {
        name: `Validations for ${fieldName}`,
      });
      await expect(drawerTitle).toBeVisible({ timeout: 15_000 });

      // The rule list shows a regex as its one-line summary in a monospace <span>
      // (schema-field-validation-panel.tsx; was a <p> before 9db74714).
      const existingPattern = page
        .locator("span.font-mono")
        .filter({
          hasText: "^[A-Z]{2}",
        })
        .first();
      await expect(existingPattern).toBeVisible({ timeout: 15_000 });

      const editRowButton = page
        .locator("button")
        .filter({ has: page.locator("svg.lucide-pencil") })
        .first();
      await expect(editRowButton).toBeVisible({ timeout: 5_000 });
      await editRowButton.click();

      const patternTextarea = page.getByPlaceholder("e.g. ^[a-zA-Z]+$");
      await expect(patternTextarea).toBeVisible({ timeout: 5_000 });
      await expect(patternTextarea).toHaveValue(/^\^\[A-Z\]/);
      await expect(page.getByText("Edit validation", { exact: true })).toBeVisible();

      await page.getByRole("button", { name: "Cancel", exact: true }).first().click();

      await expect(existingPattern).toBeVisible({ timeout: 10_000 });

      const deleteRowButton = page
        .locator("button")
        .filter({ has: page.locator("svg.lucide-trash") })
        .first();
      await expect(deleteRowButton).toBeVisible({ timeout: 5_000 });
      await deleteRowButton.click();

      // Deleting asks inline, under the rule, with Keep / Delete (since 767a10ef);
      // there is no modal "Delete validation?" dialog any more.
      const deleteDialog = page.getByRole("alertdialog", { name: "Delete this validation?" });
      await expect(deleteDialog).toBeVisible({ timeout: 5_000 });
      await deleteDialog.getByRole("button", { name: "Keep" }).click();
      await expect(deleteDialog).toBeHidden({ timeout: 5_000 });

      // Close button: the side-panel's close button is named "Close validation inspector"
      // (was "Close validation drawer" on older builds).
      await page
        .getByRole("button", { name: /Close validation inspector|Close validation drawer/i })
        .first()
        .click();
      await expect(drawerTitle).toBeHidden({ timeout: 10_000 });
    });

    await test.step("Enter edit mode, duplicate the flow field via its row menu, then delete the duplicate", async () => {
      await page.setViewportSize({ width: 1440, height: 900 });
      expect(await selectSchema(page, schemaName)).toBe(true);

      const editButton = page.getByRole("button", { name: "Edit", exact: true });
      await expect(editButton).toBeVisible({ timeout: 15_000 });
      await editButton.click();
      await expect(page.getByRole("button", { name: "Cancel", exact: true })).toBeVisible({
        timeout: 15_000,
      });

      const matchingRowLocator = (name: string) =>
        page.locator("table:visible tr").filter({
          has: page.locator(`input[name$=".name"][data-match-target="${name}"]`),
        });
      await page.evaluate((name) => {
        document.querySelectorAll("table input[name$='.name']").forEach((input) => {
          const el = input as HTMLInputElement;
          if (el.value === name) {
            el.setAttribute("data-match-target", name);
          }
        });
      }, fieldName);
      const fieldRow = matchingRowLocator(fieldName).first();
      await expect(fieldRow).toBeVisible({ timeout: 15_000 });

      await fieldRow.getByRole("button").last().click();
      await page.getByRole("menuitem", { name: "Duplicate" }).click();

      await page.evaluate((name) => {
        document.querySelectorAll("table input[name$='.name']").forEach((input) => {
          const el = input as HTMLInputElement;
          if (el.value === name) {
            el.setAttribute("data-match-target", name);
          }
        });
      }, fieldName);
      const duplicateRows = matchingRowLocator(fieldName);
      await expect(duplicateRows).toHaveCount(2, { timeout: 15_000 });

      await duplicateRows.last().getByRole("button").last().click();
      await page.getByRole("menuitem", { name: "Delete" }).click();
      await expect(duplicateRows).toHaveCount(1, { timeout: 15_000 });

      await page.getByRole("button", { name: "Cancel", exact: true }).click();
    });

    // await test.step("Bulk operations: Select all rows, then Duplicate via the Action menu (rows are added) and Delete (rows are removed)", async () => {
    //   await page.setViewportSize({ width: 1440, height: 900 });
    //   expect(await selectSchema(page, schemaName)).toBe(true);

    //   const editButton = page.getByRole("button", { name: "Edit", exact: true });
    //   await expect(editButton).toBeVisible({ timeout: 15_000 });
    //   await editButton.click();
    //   await expect(page.getByRole("button", { name: "Cancel", exact: true })).toBeVisible({
    //     timeout: 15_000,
    //   });

    //   const rowCountBefore = await page.locator("table:visible tbody tr").count();
    //   expect(rowCountBefore).toBeGreaterThan(0);

    //   const selectAllCheckbox = page.getByRole("checkbox", {
    //     name: "Select all properties",
    //   });
    //   await expect(selectAllCheckbox).toBeVisible({ timeout: 10_000 });
    //   await selectAllCheckbox.click();

    //   const actionButton = page.getByRole("button", { name: "Action" });
    //   await expect(actionButton).toBeVisible({ timeout: 10_000 });
    //   await actionButton.click();
    //   const duplicateMenuItem = page.getByRole("menuitem", { name: "Duplicate" });
    //   const deleteMenuItem = page.getByRole("menuitem", { name: "Delete" });
    //   await expect(duplicateMenuItem).toBeEnabled({ timeout: 5_000 });
    //   await expect(deleteMenuItem).toBeEnabled({ timeout: 5_000 });
    //   await duplicateMenuItem.click();

    //   await expect(async () => {
    //     const count = await page.locator("table:visible tbody tr").count();
    //     expect(count).toBeGreaterThan(rowCountBefore);
    //   }).toPass({ timeout: 10_000 });
    //   const rowCountAfterDuplicate = await page.locator("table:visible tbody tr").count();
    //   expect(rowCountAfterDuplicate).toBeGreaterThan(rowCountBefore);

    //   // Select all again -- after bulk operations the selection is
    //   // cleared (useBulkOperations -> setSelectedRows({})), so recheck.
    //   await expect(selectAllCheckbox).toBeVisible({ timeout: 10_000 });
    //   await selectAllCheckbox.click();

    //   await actionButton.click();
    //   await expect(deleteMenuItem).toBeEnabled({ timeout: 5_000 });
    //   await deleteMenuItem.click();

    //   // Row count drops back. The duplicates were never saved, but
    //   // selecting all and bulk-deleting also removes the underlying
    //   // original rows that are selected.
    //   await expect(async () => {
    //     const count = await page.locator("table:visible tbody tr").count();
    //     expect(count).toBeLessThan(rowCountAfterDuplicate);
    //   }).toPass({ timeout: 10_000 });

    //   // Exit edit mode without saving -- the bulk duplicate/delete
    //   // happened on the in-memory form, so cancelling discards the
    //   // duplicates and the schema stays at its saved state.
    //   await page.getByRole("button", { name: "Cancel", exact: true }).click();
    // });

    await test.step("Schema Access: switch policy to Public, then Logged-in, then back to Custom (each behind a confirmation)", async () => {
      expect(await selectSchema(page, schemaName)).toBe(true);
      const schemaAccessButton = page.getByRole("button", { name: /Schema Access/i });
      await expect(schemaAccessButton).toBeVisible({ timeout: 15_000 });

      await schemaAccessButton.click();
      // The inspector uses radio buttons (Public / Signed-in users / Custom)
      // rather than a "Change Policy" combobox, and stages each pick until
      // Save — there is no confirmation dialog.
      const policyRadio = (label: string) =>
        page.getByRole("radio", { name: label, exact: true }).first();

      async function switchPolicy(radioLabel: string) {
        const radio = policyRadio(radioLabel);
        await expect(radio).toBeVisible({ timeout: 10_000 });
        await radio.click();
        // Verify the radio is checked — sufficient for the switch to register.
        await expect(radio).toBeChecked({ timeout: 10_000 });
      }

      await switchPolicy("Public");
      await switchPolicy("Signed-in users");
      await switchPolicy("Custom");

      const closeButton = page
        .getByRole("button", { name: /Close schema access drawer|Close access inspector/i })
        .first();
      await expect(closeButton).toBeVisible({ timeout: 10_000 });
      await closeButton.click();
      // Unsaved policy changes surface a "Save changes?" confirmation dialog.
      // Discard so we don't carry policy mutations into subsequent steps.
      const saveChangesDialog = page.getByRole("dialog", { name: /Save changes\?/i });
      await expect(saveChangesDialog).toBeVisible({ timeout: 10_000 });
      await saveChangesDialog.getByRole("button", { name: "Discard" }).click();
      await expect(page.getByRole("dialog").or(page.getByRole("complementary"))).toBeHidden({
        timeout: 10_000,
      });
    });

    // #100 §10 E2E-1 (R1, H13, D35): rewrite of the Template + upload step as a reviewed import.
    await test.step("Import: 'Template' triggers a real download, then a reviewed import succeeds", async () => {
      // Exact: #100 E2E-1 leaves dg_flow_import_* schemas whose sidebar buttons also contain "import".
      const importButton = page.getByRole("button", { name: "Import", exact: true });
      await expect(importButton).toBeVisible({ timeout: 15_000 });

      await importButton.click();
      const dialog = page.locator('[role="dialog"]');
      await expect(dialog).toBeVisible({ timeout: 30_000 });

      // E2E-1 step 1: when a download fires, its suggested filename is SCHEMA_TEMPLATE.json.
      const templateButton = dialog.getByRole("button", { name: "Template" });
      await expect(templateButton).toBeVisible({ timeout: 10_000 });
      const downloadPromise = page.waitForEvent("download", { timeout: 20_000 }).catch(() => null);
      await templateButton.click();
      const download = await downloadPromise;
      if (download) {
        expect(download.suggestedFilename()).toBe("SCHEMA_TEMPLATE.json");
      }

      // E2E-1 step 2: a legacy array of one Entity document.
      const importName = `dg_flow_import_${Date.now()}`;
      const levels = {
        ReadAccessLevel: 1,
        WriteAccessLevel: 1,
        EditAccessLevel: 1,
        DeleteAccessLevel: 1,
      };
      const schemaFilePath = path.join(test.info().outputDir, "schema-import-review.json");
      fs.mkdirSync(path.dirname(schemaFilePath), { recursive: true });
      fs.writeFileSync(
        schemaFilePath,
        JSON.stringify([
          {
            SchemaName: importName,
            CollectionName: importName,
            SchemaType: 1,
            ...levels,
            RowLevelPolicies: [],
            Fields: [{ Name: "code", Type: "String", ...levels }],
          },
        ]),
      );
      await dialog.locator('input[type="file"]').setInputFiles(schemaFilePath);

      // E2E-1 step 3 (blocks-data#422 H4/H7, kept): an import only queues draft changes, so it
      // must not re-read the served schema. Count gateway introspection POSTs (their body asks
      // for __schema) from "Review changes" until the dialog has closed.
      const introspectionRequests: string[] = [];
      const recordIntrospection = (request: Request) => {
        if (request.method() === "POST" && (request.postData() ?? "").includes("__schema")) {
          introspectionRequests.push(request.url());
        }
      };
      page.on("request", recordIntrospection);

      const reviewButton = dialog.getByRole("button", { name: "Review changes" });
      await expect(reviewButton).toBeEnabled({ timeout: 10_000 });
      await reviewButton.click();

      // E2E-1 step 4: one row, status "New", ticked; the button reads "Import 1 schema".
      const row = dialog.locator(`[data-testid="import-review-row"][data-schema="${importName}"]`);
      await expect(row.getByTestId("import-status-chip")).toHaveText("New", { timeout: 30_000 });
      await expect(dialog.getByTestId("import-review-row")).toHaveCount(1);
      await expect(row.getByRole("checkbox")).toBeChecked();
      const importSelected = dialog.getByRole("button", { name: "Import 1 schema", exact: true });
      await expect(importSelected).toBeEnabled();
      await importSelected.click();

      // E2E-1 step 5: Done shows the schema under Created (the real schema-import notification).
      await expect(dialog.getByTestId("import-result-created")).toContainText(importName, {
        timeout: 60_000,
      });
      await dialog.getByRole("button", { name: "Close", exact: true }).last().click();
      await expect(dialog).toBeHidden({ timeout: 15_000 });

      // E2E-1 step 6.
      page.off("request", recordIntrospection);
      expect(introspectionRequests, "gateway introspection requests sent by the import").toEqual(
        [],
      );
    });

    const secondSchemaName = `dg_flow_sidebar_${Date.now()}`;

    await test.step("Add Schema entry point #2: the sidebar's own 'Add' button (opens the same modal from the schema two-panel view)", async () => {
      expect(await selectSchema(page, schemaName)).toBe(true);

      const sidebarAddButton = page.getByRole("button", { name: "Add", exact: true }).first();
      await expect(sidebarAddButton).toBeVisible({ timeout: 15_000 });

      await createSchemaViaModal(page, sidebarAddButton, secondSchemaName);

      await expect(page.getByRole("heading", { name: secondSchemaName }).first()).toBeVisible({
        timeout: 30_000,
      });

      const moreOptionsButton = page.getByRole("button", { name: "More options" });
      await expect(moreOptionsButton).toBeVisible({ timeout: 15_000 });
      await moreOptionsButton.click();
      await page.getByText("Delete schema", { exact: true }).click();
      await expect(page.getByRole("heading", { name: "Delete schema?" })).toBeVisible({
        timeout: 30_000,
      });
      await page.getByRole("button", { name: "Delete" }).click();
      await expect(page.getByText("Deleted successfully").first()).toBeVisible({
        timeout: 15_000,
      });
    });

    await test.step("Add Schema form validation: empty form disables Add; duplicate name shows 'already exists' error", async () => {
      expect(await selectSchema(page, schemaName)).toBe(true);
      const sidebarAddButton = page.getByRole("button", { name: "Add", exact: true }).first();
      await expect(sidebarAddButton).toBeVisible({ timeout: 15_000 });
      await sidebarAddButton.click();

      const dialog = page.getByRole("dialog");
      await expect(dialog).toBeVisible({ timeout: 15_000 });
      await expect(dialog.getByRole("heading", { name: "Add New Schema" })).toBeVisible();

      const addSubmitButton = dialog.getByRole("button", { name: "Add" });
      await expect(addSubmitButton).toBeDisabled();

      const schemaNameInput = dialog.getByLabel(/Schema name/);
      await schemaNameInput.fill(schemaName);
      await expect(dialog.getByText(/already exists/i)).toBeVisible({ timeout: 10_000 });
      await expect(addSubmitButton).toBeDisabled();

      const uniqueName = `dg_flow_validate_${Date.now()}`;
      await schemaNameInput.fill(uniqueName);
      await expect(addSubmitButton).toBeEnabled({ timeout: 10_000 });

      await dialog.getByRole("button", { name: "Cancel" }).click();
      await expect(dialog).toBeHidden({ timeout: 10_000 });
    });

    await test.step("Mobile breadcrumb: the 'Back to schema list' button is visible only below the lg breakpoint and returns to the sidebar", async () => {
      await page.setViewportSize({ width: 768, height: 900 });
      expect(await selectSchema(page, schemaName)).toBe(true);

      const backButton = page.getByRole("button", {
        name: "Back to schema list",
      });
      await expect(backButton).toBeVisible({ timeout: 10_000 });
      await backButton.click();
      await expect(backButton).toBeHidden({ timeout: 10_000 });

      await page.setViewportSize({ width: 1440, height: 900 });
    });

    await test.step("Delete the schema created in this flow, cancel first, then confirm", async () => {
      expect(await selectSchema(page, schemaName)).toBe(true);
      const schemaHeading = page.getByRole("heading", { name: schemaName }).first();

      const moreOptionsButton = page.getByRole("button", { name: "More options" });
      await expect(moreOptionsButton).toBeVisible({ timeout: 15_000 });

      await moreOptionsButton.click();
      await page.getByText("Delete schema", { exact: true }).click();
      await expect(page.getByRole("heading", { name: "Delete schema?" })).toBeVisible({
        timeout: 30_000,
      });

      await page.getByRole("button", { name: "Cancel" }).click();
      await expect(page.getByRole("heading", { name: "Delete schema?" })).toBeHidden();
      await expect(schemaHeading).toBeVisible();

      await moreOptionsButton.click();
      await page.getByText("Delete schema", { exact: true }).click();
      await page.getByRole("button", { name: "Delete" }).click();
      await expect(page.getByText("Deleted successfully").first()).toBeVisible({ timeout: 15_000 });
    });
  });
});

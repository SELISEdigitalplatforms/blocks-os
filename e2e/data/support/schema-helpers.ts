import fs from "fs";
import path from "path";
import { expect, test, type Locator, type Page } from "@playwright/test";
import { confirmSchemaStructureSaved } from "./confirm-schema-saved";
import { openDataGateway, selectSchema } from "./open-data-gateway";
import { waitVisible } from "./wait-visible";

/**
 * Schema helpers shared by this week's new specs (#98, #99, #100, #114, #132, #55). They are the
 * steps of the helpers in data-gateway-advanced.spec.ts (createSchema :69, addStringField :165,
 * deleteCurrentSchema :196, startNewProperty/saveNewProperty, publishPendingSchemas), which the
 * specs' §10 name as "the suite's createSchema steps".
 */

/** Open toasts (use-toast TOAST_LIMIT 1); CSS, as an open dialog hides the viewport from role queries. */
export function toasts(page: Page): Locator {
  return page.locator("[role='region'][aria-label^='Notifications'] li[data-state='open']");
}

export async function createSchema(
  page: Page,
  name: string,
  schemaType: "Entity" | "Child" = "Entity",
): Promise<void> {
  await openDataGateway(page);
  const ready = page
    .getByRole("heading", { name: "Security Assessment" })
    .or(page.getByText("No schemas yet", { exact: true }))
    .or(page.getByRole("heading", { name: "Schemas", exact: true }))
    .or(page.getByText("Select a schema from the sidebar to view its details."))
    .first();
  await expect(ready).toBeVisible({ timeout: 30_000 });

  const labeled = page.getByRole("button", { name: /Add Schema/i });
  const newSchema = page.getByRole("button", { name: /New schema/i });
  if (await waitVisible(labeled, 3_000)) await labeled.first().click();
  else if (await waitVisible(newSchema, 3_000)) await newSchema.first().click();
  else await page.getByRole("button", { name: /^Add$/ }).first().click();

  const dialog = page.getByRole("dialog").filter({
    has: page.getByRole("heading", { name: "Add New Schema" }),
  });
  await expect(dialog).toBeVisible({ timeout: 30_000 });
  if (schemaType === "Child") {
    await dialog.locator("#schemaType").or(dialog.getByRole("combobox")).first().click();
    await page.getByRole("option", { name: "Child" }).click();
  }
  const nameInput = dialog.getByLabel(/Schema name/);
  await nameInput.click();
  await nameInput.fill("");
  await nameInput.pressSequentially(name, { delay: 15 });
  await nameInput.blur();
  const entityInput = dialog.locator("#entityName");
  if (await waitVisible(entityInput, 2_000)) {
    const derived = await expect
      .poll(() => entityInput.inputValue().catch(() => ""), { timeout: 3_000 })
      .not.toBe("")
      .then(() => true)
      .catch(() => false);
    if (!derived) {
      await entityInput.fill(`sb_${name}s`);
      await entityInput.blur();
    }
  }
  const addBtn = dialog.getByRole("button", { name: "Add", exact: true });
  await expect(addBtn).toBeEnabled({ timeout: 15_000 });
  await addBtn.click();
  const closed = await dialog
    .waitFor({ state: "hidden", timeout: 12_000 })
    .then(() => true)
    .catch(() => false);
  if (!closed) {
    // A duplicate-name create is refused server-side, so a second click is safe.
    await addBtn.click();
    await expect(dialog).toBeHidden({ timeout: 20_000 });
  }
  const created = page
    .getByRole("button", { name })
    .or(page.locator("aside").getByText(name, { exact: true }))
    .first();
  await expect(created).toBeVisible({ timeout: 45_000 });
  await created.click();
  await expect(page.getByRole("heading", { name }).first()).toBeVisible({ timeout: 30_000 });
}

/**
 * Enters edit mode and starts a new property row named `name`, retrying a dropped edit mode
 * (a late details refetch after a save force-exits edit mode, see data-gateway-advanced.spec.ts).
 */
export async function startNewProperty(page: Page, name: string): Promise<void> {
  await page.setViewportSize({ width: 1440, height: 900 });
  let lastDetails = Date.now();
  const onRequest = (request: { url(): string }) => {
    if (new URL(request.url()).pathname.endsWith("/schemas/get-by-id")) lastDetails = Date.now();
  };
  page.on("request", onRequest);
  try {
    await expect
      .poll(() => Date.now() - lastDetails, { timeout: 30_000, intervals: [500] })
      .toBeGreaterThan(3_000);
  } catch {
    // still noisy after 30 s: the retry below handles a dropped edit mode
  } finally {
    page.off("request", onRequest);
  }
  await expect(async () => {
    const cancel = page.getByRole("button", { name: "Cancel", exact: true });
    if (!(await cancel.isVisible().catch(() => false))) {
      await page.getByRole("button", { name: "Edit", exact: true }).click();
      await expect(cancel).toBeVisible({ timeout: 10_000 });
    }
    const last = page.locator("table:visible").getByPlaceholder("Click to edit").last();
    if ((await last.inputValue({ timeout: 1_000 }).catch(() => "x")) !== "") {
      await page.getByRole("button", { name: "+ Add property" }).click();
    }
    await expect(last).toBeVisible({ timeout: 5_000 });
    await last.scrollIntoViewIfNeeded();
    await last.fill(name);
    await expect(last).toHaveValue(name);
    await expect(cancel).toBeVisible();
  }).toPass({ timeout: 90_000 });
}

/** Saves the structure being edited (Save, then Update) and waits for the saved state. */
export async function saveStructure(page: Page): Promise<void> {
  await page.getByRole("button", { name: "Save", exact: true }).click({ timeout: 15_000 });
  await page.getByRole("button", { name: "Update" }).click({ timeout: 15_000 });
  await confirmSchemaStructureSaved(page);
}

/** Adds one String property `name` to the selected schema and saves it. */
export async function addStringField(page: Page, name: string): Promise<void> {
  await expect(async () => {
    await startNewProperty(page, name);
    await page.getByRole("button", { name: "Save", exact: true }).click({ timeout: 10_000 });
    await page.getByRole("button", { name: "Update" }).click({ timeout: 10_000 });
  }).toPass({ timeout: 180_000 });
  await confirmSchemaStructureSaved(page);
  await expect(page.locator("table:visible").getByTitle(name, { exact: true }).first()).toBeVisible(
    { timeout: 15_000 },
  );
}

export async function deleteCurrentSchema(page: Page): Promise<void> {
  await page.getByRole("button", { name: "More options" }).click({ timeout: 15_000 });
  await page.getByText("Delete schema", { exact: true }).click();
  await expect(page.getByRole("heading", { name: "Delete schema?" })).toBeVisible({
    timeout: 30_000,
  });
  await page.getByRole("button", { name: "Delete" }).click();
  await expect(page.getByText("Deleted successfully").first()).toBeVisible({ timeout: 15_000 });
}

/** Publishes every pending draft of the shared project from the schema page of `name`. */
export async function publishPendingSchemas(page: Page, name: string): Promise<void> {
  expect(await selectSchema(page, name)).toBe(true);
  const pendingCount = page.getByText(/\d+ unpublished/);
  await expect(pendingCount).toBeVisible({ timeout: 15_000 });
  await page.getByRole("button", { name: "Publish", exact: true }).click();
  await expect(page.getByText("Schemas published successfully").first()).toBeVisible({
    timeout: 45_000,
  });
  await expect(pendingCount).toBeHidden({ timeout: 15_000 });
}

/**
 * Best-effort residue guard: deletes each listed schema, in order (referencing schemas first), and
 * swallows errors so cleanup never masks the real failure. Same as data-gateway-advanced's afterEach.
 */
export async function deleteSchemas(page: Page, names: string[]): Promise<void> {
  for (const name of names) {
    try {
      await page.setViewportSize({ width: 1440, height: 900 });
      if (
        await page
          .getByRole("dialog")
          .isVisible()
          .catch(() => false)
      ) {
        await page.keyboard.press("Escape");
      }
      const checkpoint = page.getByRole("heading", { name: "Save changes?" });
      if (await waitVisible(checkpoint, 1_000)) {
        await page.getByRole("button", { name: "Discard" }).click();
      }
      if (await selectSchema(page, name)) await deleteCurrentSchema(page);
    } catch (error) {
      test.info().annotations.push({ type: "cleanup", description: `${name}: ${String(error)}` });
    }
  }
}

/** Access level 1 on all four operations, as #100 E2E-1's legacy document uses. */
const LEVELS = {
  ReadAccessLevel: 1,
  WriteAccessLevel: 1,
  EditAccessLevel: 1,
  DeleteAccessLevel: 1,
};

export type LegacyField = { Name: string; Type: string; EnumValues?: string[] };

/**
 * A legacy schema file (an array of documents, no content hash), the shape of #100 §10 E2E-1:
 * SchemaType 1 = Entity, access levels 1, no row-level policies.
 */
export function legacySchemaDocument(
  name: string,
  fields: LegacyField[] = [{ Name: "code", Type: "String" }],
  extra: Record<string, unknown> = {},
) {
  return {
    SchemaName: name,
    CollectionName: name,
    SchemaType: 1,
    ...extra,
    ...LEVELS,
    RowLevelPolicies: [],
    Fields: fields.map((field) => ({ ...field, ...LEVELS })),
  };
}

export function writeLegacySchemaFile(filePath: string, documents: unknown[]): string {
  fs.mkdirSync(path.dirname(filePath), { recursive: true });
  fs.writeFileSync(filePath, JSON.stringify(documents, null, 2));
  return filePath;
}

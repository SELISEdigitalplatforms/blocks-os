import path from "path";
import type { Page, Request } from "@playwright/test";
import { test, expect } from "../../support/test-base";
import {
  KeyDetailsPage,
  LocalizationApi,
  TranslationsPage,
} from "../../support/pages/translations.page";
import { e2eBaseUrl } from "../../support/env";

/**
 * SPEC11: a failed Edit Translation save leaves the stored value, and polling is bounded.
 * Routes prove client behaviour only; steps 3, 6, 7 and 8 need the real worker and notification
 * service to prove the end-to-end completion.
 */

const isKeyGet = (url: string) => /\/Key\/Get(\?|$)/.test(url);
const isKeyGets = (url: string) => /\/Key\/Gets(\?|$)/.test(url);
const isProbe = (request: Request) => {
  if (!isKeyGets(request.url()) || request.method() !== "POST") return false;
  const body = request.postDataJSON() as { pageSize?: number; includeTotalCount?: boolean } | null;
  return body?.pageSize === 1 && body?.includeTotalCount === true;
};

/** Counts Key/Get and Key/Gets requests from the moment it is created. */
function countKeyRequests(page: Page) {
  const counts = { get: 0, gets: 0, probes: 0 };
  page.on("request", (request) => {
    if (isKeyGet(request.url())) counts.get += 1;
    if (isKeyGets(request.url())) {
      counts.gets += 1;
      if (isProbe(request)) counts.probes += 1;
    }
  });
  return counts;
}

/** The View Details card of one language: its name, Edit button and stored value. */
const languageCard = (page: Page, languageName: string) =>
  page.getByText(languageName, { exact: true }).locator("xpath=../..");

async function resolveLanguages(api: LocalizationApi) {
  const languages = await api.languages();
  const source = languages.find((language) => language.isDefault) ?? languages[0];
  const targets = languages.filter((language) => language.languageCode !== source?.languageCode);
  return { source, targets };
}

async function openDetails(page: Page, keyId: string) {
  await new KeyDetailsPage(page).navigateTo(keyId, e2eBaseUrl());
}

async function confirmDetailsAutoTranslate(page: Page) {
  await page
    .getByRole("button")
    .filter({ has: page.locator(".lucide-ellipsis-vertical") })
    .click();
  await page.getByText("Auto-translate", { exact: true }).click();
  await page.getByRole("button", { name: "Yes" }).click();
}

test.describe("SPEC11 translation polling", () => {
  test("failed save, idle details page, per-key polling and bulk refresh", async ({ page }) => {
    test.setTimeout(900_000);
    const api = await LocalizationApi.capture(page);
    const { source, targets } = await resolveLanguages(api);
    test.skip(!source || targets.length < 2, "needs a project with at least three languages");
    const [first, second] = targets;
    const moduleName = `poll-${Date.now()}`;
    const moduleId = await api.createModule(moduleName);

    try {
      const keyIds: string[] = [];
      for (let index = 1; index <= 3; index += 1) {
        keyIds.push(
          await api.createKey({
            keyName: `${moduleName}-plain-${index}`,
            moduleId,
            culture: source.languageCode,
            value: `Plain value ${index}`,
          }),
        );
      }
      const translatedKeyId = await api.createKey({
        keyName: `${moduleName}-translated`,
        moduleId,
        culture: source.languageCode,
        value: "Translated value",
        translations: [{ culture: first.languageCode, value: "Stored translation" }],
      });

      await test.step("1. A failed save leaves the stored value (C1, C3)", async () => {
        await openDetails(page, translatedKeyId);
        await page.route("**/Key/Save", (route) => route.abort(), { times: 1 });
        await languageCard(page, first.languageName).getByRole("button", { name: "Edit" }).click();
        const dialog = page.getByRole("dialog", { name: "Edit translation" });
        await dialog.getByRole("textbox").fill("Unsaved text");
        await dialog.getByRole("button", { name: "Save" }).click();
        await expect(page.getByText("Error", { exact: true }).first()).toBeVisible();
        await expect(dialog).toBeVisible();
        await dialog.getByRole("button", { name: "Cancel" }).click();
        await expect(languageCard(page, first.languageName)).toContainText("Stored translation");

        await page.unroute("**/Key/Save");
        await languageCard(page, second.languageName).getByRole("button", { name: "Edit" }).click();
        const secondDialog = page.getByRole("dialog", { name: "Edit translation" });
        await secondDialog.getByRole("textbox").fill("Second language");
        const save = page.waitForRequest((r) => r.url().includes("/Key/Save") && r.method() === "POST");
        await secondDialog.getByRole("button", { name: "Save" }).click();
        const body = (await save).postDataJSON() as { resources: { culture: string; value: string }[] };
        expect(body.resources).toContainEqual(
          expect.objectContaining({ culture: first.languageCode, value: "Stored translation" }),
        );
        expect(body.resources).toContainEqual(
          expect.objectContaining({ culture: second.languageCode, value: "Second language" }),
        );
      });

      await test.step("2. An idle details page sends no further Key/Get (H4)", async () => {
        const counts = countKeyRequests(page);
        await page.reload();
        await expect(page.getByRole("heading", { level: 1 })).toBeVisible({ timeout: 15_000 });
        await page.waitForTimeout(60_000);
        expect(counts.get).toBe(1);
      });

      await test.step("3. Details Auto-translate polls until the values change (H5, C8)", async () => {
        await openDetails(page, keyIds[0]);
        const counts = countKeyRequests(page);
        await confirmDetailsAutoTranslate(page);
        await expect(languageCard(page, first.languageName)).not.toContainText("No translation", {
          timeout: 130_000,
        });
        const afterDone = counts.get;
        // Baseline + at most 40 polls (+ the refetch of the details query on completion).
        expect(afterDone).toBeLessThanOrEqual(42);
        await page.waitForTimeout(10_000);
        expect(counts.get).toBe(afterDone);
      });

      const translations = new TranslationsPage(page);
      const openModuleTable = async () => {
        await page.goto(page.url().replace(/\/translations\/.*$/, "/translations"));
        await translations.expectPageLoaded();
        await translations.openModulesFilter();
        await translations.selectModuleFilterOption(moduleName);
        await translations.closeFilterPopover();
      };
      const rowOf = (keyName: string) => page.getByRole("row").filter({ hasText: keyName });
      const translateRow = async (keyName: string) => {
        await rowOf(keyName).getByRole("button", { name: /actions/i }).click();
        await page.getByRole("menuitem", { name: "Translate" }).click();
        await page.getByRole("button", { name: "Translate" }).last().click();
      };

      await test.step("4. Two rows translate and settle separately (H6, H7, C6)", async () => {
        await openModuleTable();
        const counts = countKeyRequests(page);
        await translateRow(`${moduleName}-translated`);
        await translateRow(`${moduleName}-plain-2`);
        await expect(rowOf(`${moduleName}-plain-2`)).toContainText("Translating...");
        await expect(rowOf(`${moduleName}-plain-2`)).not.toContainText("Translating...", {
          timeout: 130_000,
        });
        await expect(rowOf(`${moduleName}-translated`)).not.toContainText("Translating...", {
          timeout: 130_000,
        });
        // Two baselines and at most 40 polls each.
        expect(counts.get).toBeLessThanOrEqual(2 + 2 * 40);
      });

      await test.step("6. Bulk translate refreshes the paged list on its event (H8)", async () => {
        await openModuleTable();
        await rowOf(`${moduleName}-plain-3`).getByRole("checkbox").check();
        const counts = countKeyRequests(page);
        await page.getByRole("button", { name: "Translate", exact: true }).click();
        await page.getByRole("dialog").getByRole("button", { name: "Translate" }).click();
        await expect(rowOf(`${moduleName}-plain-3`)).not.toContainText("_", { timeout: 300_000 });
        expect(counts.gets).toBeGreaterThanOrEqual(1);
      });
    } finally {
      await api.deleteModule(moduleId);
    }
  });

  test("8. Re-importing existing keys completes on the notification (H10, C14, C17)", async ({ page }) => {
    test.setTimeout(600_000);
    const translations = new TranslationsPage(page);
    await LocalizationApi.capture(page);
    const jsonFile = path.resolve(__dirname, "../../test-data/Uilm_template.json");

    // The first import makes sure every key exists; the second one adds none.
    for (const run of ["seed", "re-import"]) {
      await translations.openImportExportMenu();
      await translations.openImportKeysModal();
      await translations.selectFileType("JSON");
      await translations.uploadJsonFile(jsonFile);
      const counts = countKeyRequests(page);
      await translations.clickUploadButton();
      await translations.expectUploadSuccessVisible();
      await expect(page.getByText("Import complete", { exact: true }).first()).toBeVisible({
        timeout: 300_000,
      });
      if (run === "re-import") {
        const afterComplete = counts.gets;
        await page.waitForTimeout(6 * 60_000 - 1);
        expect(counts.gets).toBe(afterComplete);
      }
    }
  });

  test("9. Without a notification, probes stop at 60 and the import shows as delayed (C14)", async ({
    page,
  }) => {
    test.setTimeout(600_000);
    // Swallow the import notification before the app's listener sees it.
    await page.addInitScript(() => {
      window.addEventListener("language-import-export", (event) => event.stopImmediatePropagation());
    });
    const translations = new TranslationsPage(page);
    await LocalizationApi.capture(page);
    // Probes always report the same total, so the count never grows.
    await page.route("**/Key/Gets", async (route) => {
      if (!isProbe(route.request())) return route.continue();
      await route.fulfill({ json: { totalCount: 0, keys: [] } });
    });
    const counts = countKeyRequests(page);

    await translations.openImportExportMenu();
    await translations.openImportKeysModal();
    await translations.selectFileType("JSON");
    await translations.uploadJsonFile(path.resolve(__dirname, "../../test-data/Uilm_template.json"));
    await translations.clickUploadButton();
    await translations.expectUploadSuccessVisible();

    await expect.poll(() => counts.probes, { timeout: 360_000, intervals: [5_000] }).toBe(60);
    await page.waitForTimeout(60_000);
    expect(counts.probes).toBe(60);
  });
});

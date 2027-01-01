import type { Page, Request } from "@playwright/test";
import { test, expect } from "../../support/test-base";
import { ExportKeysDialog } from "../../support/components/export-keys-dialog";
import { LocalizationApi, TranslationsPage } from "../../support/pages/translations.page";
import { openProjectRoute, openTranslations } from "../../support/localization-helpers";

// SPEC24 §10: the "Export keys" dialog, completion tracking across Localization pages and Export History,
// against the deployed console, API and worker (SPEC23 deployed). The suite creates two modules with keys and
// removes them afterwards; export records and files are kept (retention: keep forever).

const RUN = Date.now().toString(36);
const MODULE_A = `e2e-exp-a-${RUN}`;
const MODULE_B = `e2e-exp-b-${RUN}`;
const DOWNLOAD_TIMEOUT = 120_000;
const isExportRequest = (r: Request) =>
  r.url().includes("/Key/UilmExport") && r.method() === "POST";

async function openDialog(page: Page): Promise<ExportKeysDialog> {
  const translations = new TranslationsPage(page);
  await openTranslations(page);
  await translations.openImportExportMenu();
  await translations.openExportKeysDialog();
  return new ExportKeysDialog(page);
}

test.describe("Export keys dialog and tracking (SPEC24)", () => {
  test.describe.configure({ mode: "serial" });

  let api: LocalizationApi;
  let moduleA = "";
  let moduleB = "";
  let otherLanguage = "";

  test.beforeAll(async ({ browser }) => {
    const page = await browser.newPage();
    api = await LocalizationApi.capture(page);
    const languages = await api.languages();
    const defaultLanguage = languages.find((l) => l.isDefault)?.languageCode ?? "";
    otherLanguage = languages.find((l) => !l.isDefault)?.languageCode ?? "";
    test.skip(
      !defaultLanguage || !otherLanguage,
      "The project needs a default and one other language.",
    );
    moduleA = await api.createModule(MODULE_A);
    moduleB = await api.createModule(MODULE_B);
    await api.saveKeys([
      { keyName: "A1", moduleId: moduleA, culture: defaultLanguage, value: "One" },
      { keyName: "A2", moduleId: moduleA, culture: defaultLanguage, value: "Two" },
      // Longer than an Excel cell holds: the XLSX export of module A fails (step 6).
      { keyName: "LONG", moduleId: moduleA, culture: otherLanguage, value: "x".repeat(32_768) },
      { keyName: "B1", moduleId: moduleB, culture: defaultLanguage, value: "Bee" },
      { keyName: "B2", moduleId: moduleB, culture: otherLanguage, value: "Biene" },
    ]);
    await page.close();
  });

  test.afterAll(async () => {
    if (moduleA) await api.deleteModule(moduleA);
    if (moduleB) await api.deleteModule(moduleB);
  });

  test("1-3 (H1-H6, H12, H13, C1): choose modules, languages and CSV; the file downloads", async ({
    page,
  }) => {
    const dialog = await openDialog(page);

    await test.step("Step 1 defaults, search, select, Back keeps choices", async () => {
      await dialog.expectStep(1, "Modules");
      await expect(page.getByRole("radio", { name: "All modules" })).toBeChecked();
      await expect(dialog.next).toBeEnabled();
      await dialog.chooseScope("Selected modules");
      await expect(dialog.next).toBeDisabled();
      await dialog.search.fill(MODULE_B);
      await expect(dialog.dialog.locator("li")).toHaveCount(1);
      await dialog.tick(MODULE_B);
      await dialog.expectSelectedCount(1);
      await dialog.next.click();
      await dialog.expectStep(2, "Languages");
      await dialog.back.click();
      await dialog.expectStep(1, "Modules");
      await expect(dialog.heading).toBeFocused();
      await expect(dialog.item(MODULE_B)).toBeChecked();
    });

    let body: Record<string, unknown> = {};
    await test.step("Step 2 and 3, then Export with today's date range", async () => {
      await dialog.next.click();
      await dialog.chooseScope("Selected languages");
      await dialog.tick(new RegExp(`\\(${otherLanguage}\\)`));
      await dialog.next.click();
      await dialog.chooseFormat("CSV");
      await dialog.dialog.getByRole("button", { name: "Only keys updated between" }).click();
      // Enabled days only: on the 1st, the next month's (disabled, future) "1" is also shown.
      const today = page
        .getByRole("gridcell", { name: String(new Date().getDate()), exact: true, disabled: false })
        .last();
      await today.click();
      await today.click();
      await page.getByRole("button", { name: "Apply" }).click();

      const request = page.waitForRequest(isExportRequest);
      await dialog.export();
      body = (await request).postDataJSON() as Record<string, unknown>;
      await expect(page.getByText("Export started", { exact: true })).toBeVisible();
      await expect(dialog.dialog).toBeHidden();
    });

    expect(body.appIds).toEqual([moduleB]);
    expect(body.languages).toEqual([otherLanguage]);
    expect(body).not.toHaveProperty("callerTenantId");
    expect(body).not.toHaveProperty("referenceFileId");
    expect(new Date(String(body.endDate)).getHours()).toBe(23);
    expect(String(body.endDate)).toMatch(/:59\.999Z$/);

    const download = await page.waitForEvent("download", { timeout: DOWNLOAD_TIMEOUT });
    expect(download.suggestedFilename()).toMatch(/^uilm_csv_\d{14}\.csv$/);
    const text = (await (await download.createReadStream()).toArray())
      .map((c: Buffer) => c.toString("utf8"))
      .join("");
    const withoutBom = text.charCodeAt(0) === 0xfeff ? text.slice(1) : text;
    const lines = withoutBom.split(/\r?\n/).filter(Boolean);
    expect(lines[0]).toBe(
      `ItemId,ModuleId,Module,KeyName,${otherLanguage},${otherLanguage}_CharacterLength`,
    );
    expect(lines.slice(1).every((line) => line.includes(MODULE_B))).toBe(true);
    await expect(page.getByText("Export downloaded", { exact: true })).toBeVisible();
  });

  test("4 (H7, H8, H11): two exports finish while Export History is open", async ({ page }) => {
    let dialog = await openDialog(page);
    await dialog.exportWith({ modules: [MODULE_B], format: "JSON" });
    dialog = await openDialog(page);
    await dialog.exportWith({ modules: [MODULE_B], format: "XLSX" });

    await new TranslationsPage(page).openExportHistory();
    await expect(page.getByText("In progress").first()).toBeVisible();

    const downloads = [
      await page.waitForEvent("download", { timeout: DOWNLOAD_TIMEOUT }),
      await page.waitForEvent("download", { timeout: DOWNLOAD_TIMEOUT }),
    ];
    expect(downloads.map((d) => d.suggestedFilename().split("_")[1]).sort()).toEqual([
      "json",
      "xlsx",
    ]);
    await expect(page.getByText("In progress")).toHaveCount(0, { timeout: 30_000 });
    await expect(page.getByRole("status")).toContainText(/is ready/);
  });

  test("5 (H9): a result missed outside Localization is reported on return", async ({ page }) => {
    const dialog = await openDialog(page);
    const request = page.waitForResponse((r) => isExportRequest(r.request()));
    await dialog.exportWith({ modules: [MODULE_B], format: "JSON" });
    const { fileId } = (await (await request).json()) as { fileId: string };

    await openProjectRoute(page, "dashboard");
    const record = await api.waitForUilmExport(fileId);
    expect(record.status).toBe("Ready");

    const downloadOrToast = Promise.race([
      page.waitForEvent("download", { timeout: 30_000 }).then(() => "downloaded"),
      page
        .getByText("Export ready", { exact: true })
        .waitFor({ timeout: 30_000 })
        .then(() => "offered"),
    ]);
    await openTranslations(page);
    // Started under 10 minutes ago, so it downloads; later it would be offered with a Download action.
    expect(["downloaded", "offered"]).toContain(await downloadOrToast);
  });

  test("6 (C6, H10, C16): an XLSX with a too-long value fails with its reason", async ({
    page,
  }) => {
    const dialog = await openDialog(page);
    await dialog.exportWith({ modules: [MODULE_A], format: "XLSX" });

    await expect(page.getByText("Export failed", { exact: true })).toBeVisible({
      timeout: DOWNLOAD_TIMEOUT,
    });
    await expect(page.getByText(/longer than Excel allows/).first()).toBeVisible();
    await expect(page.getByText(/check the logs/i)).toHaveCount(0);

    await new TranslationsPage(page).openExportHistory();
    const row = page.getByRole("row").filter({ hasText: "Failed" }).first();
    await expect(row).toContainText(/longer than Excel allows/);
    await expect(row.getByRole("button", { name: /^Download / })).toBeDisabled();
  });

  test("7 (C3): a 400 is shown in step 3 with the choices kept", async ({ page }) => {
    await page.route("**/Key/UilmExport", (route) =>
      route.fulfill({
        status: 400,
        json: { isSuccess: false, errors: { EndDate: "INVALID_DATE_RANGE" } },
      }),
    );
    const dialog = await openDialog(page);
    await dialog.next.click();
    await expect(dialog.next).toBeEnabled({ timeout: 15_000 });
    await dialog.next.click();
    await dialog.chooseFormat("XLSX");
    await dialog.export();

    await expect(dialog.error).toHaveText("The start date must be on or before the end date.");
    await expect(dialog.dialog).toBeVisible();
    await expect(page.getByRole("radio", { name: "XLSX" })).toBeChecked();
  });

  test("8 (C2): languages that fail to load can be retried", async ({ page }) => {
    let fail = true;
    await page.route("**/Language/GetLanguagesForCurrentTenant*", (route) =>
      fail ? route.fulfill({ status: 500, json: {} }) : route.fallback(),
    );
    const dialog = await openDialog(page);
    await dialog.next.click();
    await dialog.chooseScope("Selected languages");
    await expect(dialog.error).toContainText("Languages could not be loaded.");
    await expect(dialog.next).toBeDisabled();
    fail = false;
    await dialog.dialog.getByRole("button", { name: "Retry" }).click();
    await expect(dialog.item(new RegExp(`\\(${otherLanguage}\\)`))).toBeVisible({
      timeout: 15_000,
    });
  });

  test("9 (C7): a notification for another correlation is ignored", async ({ page }) => {
    await openTranslations(page);
    let downloaded = false;
    page.on("download", () => (downloaded = true));
    await page.evaluate(() =>
      window.dispatchEvent(
        new CustomEvent("language-import-export", {
          detail: {
            payload: { responseKey: "not-an-export-of-this-tab" },
            DenormalizedPayload: JSON.stringify({
              Message: { IsSuccess: true, FileId: "unknown" },
            }),
          },
        }),
      ),
    );
    await page.waitForTimeout(2_000);
    expect(downloaded).toBe(false);
    await expect(page.getByText("Export downloaded", { exact: true })).toHaveCount(0);
  });

  test("10 (C15): a search with no match keeps the filters visible", async ({ page }) => {
    await openTranslations(page);
    await new TranslationsPage(page).openExportHistory();
    await page.getByPlaceholder(/Search/).fill("zzz-no-match");
    await expect(page.getByText("No exports match these filters.")).toBeVisible({
      timeout: 15_000,
    });
    await expect(page.getByPlaceholder(/Search/)).toBeVisible();
    await page.getByPlaceholder(/Search/).fill("");
    await expect(page.getByRole("columnheader", { name: "Status" })).toBeVisible();
  });

  test("11 (C11, C12): bounded background requests", async ({ page }) => {
    await openTranslations(page);
    await new TranslationsPage(page).openExportHistory();
    await expect(page.getByText("In progress")).toHaveCount(0, { timeout: DOWNLOAD_TIMEOUT });
    let listCalls = 0;
    page.on("request", (r) => {
      if (r.url().includes("/Key/GetUilmExportedFiles")) listCalls++;
    });
    await page.waitForTimeout(15_000);
    expect(listCalls).toBe(0);

    const dialog = await openDialog(page);
    // Keep the export in progress for the count: hold its notification back by tracking only.
    await dialog.exportWith({ modules: [MODULE_B], format: "JSON" });
    let singleCalls = 0;
    page.on("request", (r) => {
      if (r.url().includes("/Key/GetUilmExport?")) singleCalls++;
    });
    await page.waitForTimeout(45_000);
    expect(singleCalls).toBeLessThanOrEqual(4);
  });

  test("12: screenshots of the dialog and Export History at three viewports", async ({
    page,
  }, testInfo) => {
    for (const [width, height] of [
      [1440, 900],
      [1024, 768],
      [375, 812],
    ] as const) {
      await page.setViewportSize({ width, height });
      const dialog = await openDialog(page);
      await dialog.chooseScope("Selected modules");
      await dialog.search.fill("e2e-exp");
      await testInfo.attach(`dialog-step1-${width}`, {
        body: await page.screenshot(),
        contentType: "image/png",
      });
      await dialog.next.click();
      await dialog.chooseScope("Selected languages");
      await testInfo.attach(`dialog-step2-${width}`, {
        body: await page.screenshot(),
        contentType: "image/png",
      });
      await page.keyboard.press("Escape");
      await new TranslationsPage(page).openExportHistory();
      await testInfo.attach(`history-${width}`, {
        body: await page.screenshot({ fullPage: true }),
        contentType: "image/png",
      });
      const scrollWidth = await page.evaluate(() => document.documentElement.scrollWidth);
      expect(scrollWidth).toBeLessThanOrEqual(width);
    }
  });
});

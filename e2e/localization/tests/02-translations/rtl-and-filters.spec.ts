import AxeBuilder from "@axe-core/playwright";
import path from "node:path";
import type { Page, Request } from "@playwright/test";
import { test, expect } from "../../support/test-base";
import { BulkKeyApi } from "../../support/bulk-key-api";
import { ImportReviewApi } from "../../support/import-review-api";
import { openNewKey, openTranslations } from "../../support/localization-helpers";
import { TranslationsPage } from "../../support/pages/translations.page";

// SPEC13: Export History search + date range (issue 26), the import picker with .xlf (#416)
// (issue 27), and right-to-left translation editors and values (issue 28).

const RTL_CODE = "ar-SA";
const ARABIC_VALUE = "مرحبا بالعالم";
const TEMPLATE_JSON = path.resolve(__dirname, "../../test-data/Uilm_template.json");

type LanguageRow = { languageName: string; languageCode: string; isDefault: boolean };

const isExportHistoryRequest = (request: Request) =>
  /\/Key\/GetUilmExportedFiles/.test(request.url());

async function listLanguages(api: BulkKeyApi): Promise<LanguageRow[]> {
  const response = await api.page.request.get(
    `${api.base}/Language/GetLanguagesForCurrentTenant?_=${Date.now()}`,
    { headers: api.headers },
  );
  expect(response.ok(), `list languages: HTTP ${response.status()}`).toBe(true);
  return (await response.json()) as LanguageRow[];
}

/** Adds ar-SA when the project lacks it; returns its name and whether this test added it. */
async function ensureRtlLanguage(api: BulkKeyApi): Promise<{ name: string; added: boolean }> {
  const existing = (await listLanguages(api)).find((l) => l.languageCode === RTL_CODE);
  if (existing) return { name: existing.languageName, added: false };
  const name = "Arabic (Saudi Arabia)";
  const response = await api.page.request.post(`${api.base}/Language/Save`, {
    headers: api.headers,
    data: { languageName: name, languageCode: RTL_CODE },
  });
  expect(response.ok(), `add ${RTL_CODE}: HTTP ${response.status()}`).toBe(true);
  await expect
    .poll(async () => (await listLanguages(api)).some((l) => l.languageCode === RTL_CODE))
    .toBe(true);
  return { name, added: true };
}

async function removeLanguage(api: BulkKeyApi, languageName: string) {
  await api.page.request.delete(
    `${api.base}/Language/Delete?${new URLSearchParams({ languageName }).toString()}`,
    { headers: api.headers },
  );
}

async function saveKey(
  api: BulkKeyApi,
  moduleId: string,
  keyName: string,
  resources: { culture: string; value: string }[],
) {
  const response = await api.page.request.post(`${api.base}/Key/SaveKeys`, {
    headers: api.headers,
    data: [
      {
        keyName,
        moduleId,
        isNewKey: false,
        isPartiallyTranslated: false,
        routes: [],
        context: "",
        glossaryIds: [],
        resources: resources.map((r) => ({ ...r, characterLength: r.value.length })),
      },
    ],
  });
  expect(response.ok(), `save ${keyName}: HTTP ${response.status()}`).toBe(true);
}

async function pickFirstDaysOfCurrentMonth(page: Page) {
  await page.getByRole("button", { name: "Date" }).first().click();
  const month = page.getByRole("grid").first();
  // Day 1 to 2 of the shown month: both are in the past on any run day but the 1st.
  const day = (text: string) =>
    month
      .locator('button[name="day"]:not(.day-outside)')
      .filter({ hasText: new RegExp(`^${text}$`) });
  await day("1").click();
  await day("2").click();
  await page.getByRole("button", { name: "Apply" }).click();
}

test.describe("Console filters, import picker and RTL editing", () => {
  test("Export History keeps the date range when a search is typed (issue 26)", async ({
    page,
  }) => {
    test.skip(new Date().getDate() < 3, "needs two past days in the current month");
    // The page hides its filters whenever a filtered list is empty, so the list is answered with
    // one export for every request: the test checks the requests the filters send, not the data.
    await page.route(/\/Key\/GetUilmExportedFiles/, (route) =>
      route.fulfill({
        json: {
          totalCount: 1,
          uilmExportedFiles: [
            {
              fileId: "e2e-export",
              fileName: "e2e-keys-export.json",
              createDate: new Date().toISOString(),
              createdBy: "e2e",
            },
          ],
        },
      }),
    );
    const translations = new TranslationsPage(page);
    await openTranslations(page);
    await translations.openExportHistory();
    await expect(page.getByPlaceholder("Search...").first()).toBeVisible();

    const dateRequest = page.waitForRequest(
      (request) => isExportHistoryRequest(request) && request.url().includes("StartDate"),
    );
    await pickFirstDaysOfCurrentMonth(page);
    await dateRequest;
    await expect.poll(() => new URL(page.url()).searchParams.get("startDate")).toBeTruthy();
    const { startDate, endDate } = Object.fromEntries(new URL(page.url()).searchParams);

    const requests: Request[] = [];
    page.on("request", (request) => {
      if (isExportHistoryRequest(request)) requests.push(request);
    });
    await page.getByPlaceholder("Search...").first().pressSequentially("keys", { delay: 30 });
    await page.waitForTimeout(400);

    // H1, C2: one request for the typing, with both dates and the search.
    expect(requests).toHaveLength(1);
    const sent = new URL(requests[0].url()).searchParams;
    expect(sent.get("SearchText")).toBe("keys");
    expect(sent.get("CreateDateRange.StartDate")).toBe(startDate);
    expect(sent.get("CreateDateRange.EndDate")).toBe(`${endDate.slice(0, 10)}T23:59:59.999Z`);
    const url = new URL(page.url()).searchParams;
    expect(url.get("search")).toBe("keys");
    expect(url.get("startDate")).toBe(startDate);
    expect(url.get("endDate")).toBe(endDate);

    // H3: clearing the search keeps the dates.
    await page.getByRole("button", { name: "Clear search" }).first().click();
    await expect.poll(() => new URL(page.url()).searchParams.get("search") ?? "").toBe("");
    expect(new URL(page.url()).searchParams.get("startDate")).toBe(startDate);

    // C3: Reset clears everything.
    await page.getByRole("button", { name: "Reset" }).first().click();
    await expect.poll(() => new URL(page.url()).searchParams.get("startDate") ?? "").toBe("");
  });

  // #416 (H5, C15) made .xlf an accepted import format: the picker lists it and a chosen file is accepted
  // with its XLF settings, so the earlier "no .xlf" assertions of issue 27 are inverted here.
  test("Import picker offers .xlf and accepts a chosen one (issue 27, #416 H5)", async ({
    page,
  }) => {
    const translations = new TranslationsPage(page);
    // Import keys reopens the newest open review (D17): end any an earlier spec left, to get the file step.
    await new ImportReviewApi(await BulkKeyApi.capture(page)).cancelOpenReviews();
    await openTranslations(page);
    await translations.openImportExportMenu();
    await translations.openImportKeysModal();

    const input = page.locator('input[type="file"]');
    const accept = (await input.getAttribute("accept")) ?? "";
    expect(accept).toContain(".xlf");

    await input.setInputFiles({
      name: "messages.de.xlf",
      mimeType: "application/x-xliff+xml",
      buffer: Buffer.from('<?xml version="1.0"?><xliff version="1.2"></xliff>'),
    });
    await expect(page.getByText("Invalid file type")).toHaveCount(0);
    await expect(page.getByRole("group", { name: "XLF settings" })).toBeVisible();

    // H6: an accepted format is still listed (the chosen file is removed first, as in #416 step 10).
    await page.getByRole("button", { name: "Remove messages.de.xlf" }).click();
    await input.setInputFiles(TEMPLATE_JSON);
    await translations.expectUploadedFileNameVisible("Uilm_template.json");
  });

  test("Editors and values of an RTL language are right-to-left (issue 28)", async ({ page }) => {
    test.setTimeout(180_000);
    const api = await BulkKeyApi.capture(page);
    const defaultCulture = await api.defaultCulture();
    const rtlLanguage = await ensureRtlLanguage(api);
    const moduleName = `rtl-${Date.now()}`;
    const keyName = `${moduleName}-greeting`;
    const moduleId = await api.createModule(moduleName);
    try {
      await saveKey(api, moduleId, keyName, [
        { culture: defaultCulture, value: "Hello world" },
        { culture: RTL_CODE, value: ARABIC_VALUE },
      ]);
      await expect.poll(() => api.countKeys(moduleId), { timeout: 30_000 }).toBe(1);
      const itemId = await api.findKeyId(moduleId, keyName);

      const translations = new TranslationsPage(page);
      await page.reload();
      await translations.expectPageLoaded();
      // The table shows the languages of the account's saved view; a language this test added (or
      // one an earlier run removed and added again) is not in it, so its column must be ticked.
      await translations.showViewLanguage(rtlLanguage.name);

      // H9, C11: the table cell value carries the language's direction.
      await translations.searchKeys(keyName);
      await expect(page.getByText(ARABIC_VALUE).first()).toHaveAttribute("dir", "rtl", {
        timeout: 20_000,
      });
      await expect(page.getByText("Hello world").first()).toHaveAttribute("dir", "ltr");

      // H8: the row editor.
      await translations.expandKey(keyName);
      await expect(translations.inlineTranslation(rtlLanguage.name)).toHaveAttribute("dir", "rtl");

      // H11: View Details shows the value with dir="rtl".
      await translations.openKeyDetails(itemId);
      await expect(page.getByText(ARABIC_VALUE, { exact: true })).toHaveAttribute("dir", "rtl");

      // H7, H14: Edit Translation for ar-SA.
      const dialog = await translations.openEditTranslation(rtlLanguage.name);
      await expect(translations.editTranslationTextarea).toHaveAttribute("dir", "rtl");
      const source = dialog.getByText("Hello world").locator("xpath=ancestor-or-self::*[@dir][1]");
      await expect(source).toHaveAttribute("dir", "ltr");
      await translations.editTranslationTextarea.fill(`${ARABIC_VALUE} ٢`);
      await page.screenshot({ path: test.info().outputPath("edit-translation-ar-SA.png") });

      // Accessibility: no new violations compared with an LTR language.
      const rtlViolations = await new AxeBuilder({ page }).include('[role="dialog"]').analyze();
      await translations.closeEditTranslation();
      const ltrLanguage = (await listLanguages(api)).find(
        (l) => !l.isDefault && l.languageCode !== RTL_CODE,
      );
      if (ltrLanguage) {
        await translations.openEditTranslation(ltrLanguage.languageName);
        await expect(translations.editTranslationTextarea).toHaveAttribute("dir", "ltr");
        const ltrViolations = await new AxeBuilder({ page }).include('[role="dialog"]').analyze();
        await translations.closeEditTranslation();
        const ids = (result: typeof rtlViolations) => result.violations.map((v) => v.id).sort();
        expect(ids(rtlViolations)).toEqual(ids(ltrViolations));
      }

      // H10: the Add New Key field for ar-SA.
      await openNewKey(page);
      // The row label ("<language> Translation") is a sibling of the field, not its <label>.
      const rtlField = page
        .locator("div.grid.gap-3")
        .filter({ has: page.getByText(`${rtlLanguage.name} Translation`, { exact: true }) })
        .last()
        .getByRole("textbox");
      await expect(rtlField).toHaveAttribute("dir", "rtl", { timeout: 15_000 });
    } finally {
      await api.removeModule(moduleId);
      if (rtlLanguage.added) await removeLanguage(api, rtlLanguage.name);
    }
  });
});

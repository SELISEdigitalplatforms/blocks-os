import fs from "fs";
import path from "path";
import type { Page, Request } from "@playwright/test";
import { test, expect } from "../../support/test-base";
import { BulkKeyApi } from "../../support/bulk-key-api";
import { ExportKeysDialog } from "../../support/components/export-keys-dialog";
import { ImportReviewApi, isPreviewRequest } from "../../support/import-review-api";
import { openTranslations } from "../../support/localization-helpers";
import {
  LocalizationApi,
  TranslationsPage,
  type ApiKey,
} from "../../support/pages/translations.page";
import { zipTextEntries } from "../../support/zip-entries";

// blocks-os-net-react#416 (spec §10): XLF (XLIFF 1.2) as an import and export format. Runs on dev after the merge,
// on the suite's project. English language codes only: the project's default language and one other English
// variant (en-GB, or en-AU when en-GB is the default), added for the run when missing and removed after.
// Each step names the criteria it checks. Not here by decision: performance (C14, server benchmark), a tampered
// apply (C10) and the template export (H15, C13), covered by server tests.

const FIXTURES = path.resolve(__dirname, "../../test-data/xlf");
const fixture = (name: string) => path.join(FIXTURES, name);
const JSON_FIXTURE = path.resolve(__dirname, "../../test-data/import-wizard/mixed.json");
const RUN_ID = Date.now().toString(36);
const MODULE = `e2e-xlf-${RUN_ID}`;
const NEW_MODULE = `e2e-xlf-new-${RUN_ID}`;
const KEYS = ["e2e.xlf.welcome", "e2e.xlf.save", "e2e.xlf.cancel", "e2e.xlf.hello"];
const HELLO_SOURCE = 'Hello <x id="INTERPOLATION" equiv-text="{{ name }}"/>';
const HELLO_TARGET = 'Hi <x id="INTERPOLATION" equiv-text="{{ name }}"/>';

const VIEWPORTS = [
  { width: 1440, height: 900 },
  { width: 390, height: 844 },
];
const THEMES = ["light", "dark"] as const;

type Language = { languageName: string; languageCode: string; isDefault: boolean };
type KeyWithFlag = ApiKey & { isPartiallyTranslated?: boolean };

/** A label naming a language code, "{name} ({code})"; codes are letters, digits and dashes only. */
function codeLabel(code: string): RegExp {
  expect(code).toMatch(/^[A-Za-z0-9-]+$/);
  return new RegExp(`\\(${code}\\)`); // nosemgrep: javascript.lang.security.audit.detect-non-literal-regexp.detect-non-literal-regexp
}

/** The export's entry names (spec §6.6): the short code, or the full code for codes sharing one. */
function entryNames(codes: string[]): Map<string, string> {
  const short = (code: string) => code.split("-")[0];
  const counts = new Map<string, number>();
  for (const code of codes) {
    const key = short(code).toLowerCase();
    counts.set(key, (counts.get(key) ?? 0) + 1);
  }
  return new Map(
    codes.map((code) => [
      code,
      (counts.get(short(code).toLowerCase()) ?? 0) > 1
        ? `messages.${code}.xlf`
        : `messages.${short(code)}.xlf`,
    ]),
  );
}

async function listLanguages(api: BulkKeyApi): Promise<Language[]> {
  const response = await api.page.request.get(
    `${api.base}/Language/GetLanguagesForCurrentTenant?_=${Date.now()}`,
    { headers: api.headers },
  );
  expect(response.ok(), `list languages: HTTP ${response.status()}`).toBe(true);
  return (await response.json()) as Language[];
}

/** Adds the English variant when the project lacks it; returns whether this run added it. */
async function ensureLanguage(api: BulkKeyApi, code: string, name: string): Promise<boolean> {
  if ((await listLanguages(api)).some((l) => l.languageCode === code)) return false;
  const response = await api.page.request.post(`${api.base}/Language/Save`, {
    headers: api.headers,
    data: { languageName: name, languageCode: code },
  });
  expect(response.ok(), `add ${code}: HTTP ${response.status()}`).toBe(true);
  await expect
    .poll(async () => (await listLanguages(api)).some((l) => l.languageCode === code))
    .toBe(true);
  return true;
}

async function setTheme(page: Page, theme: (typeof THEMES)[number]) {
  await page.emulateMedia({ colorScheme: theme });
  await page.evaluate((isDark) => {
    document.documentElement.classList.toggle("dark", isDark);
    document.documentElement.classList.toggle("light", !isDark);
  }, theme === "dark");
}

/** The §4 screenshots (step 12): 1440×900 and 390×844, light and dark; back to light 1440×900 after. */
async function screenshots(page: Page, name: string) {
  for (const viewport of VIEWPORTS) {
    for (const theme of THEMES) {
      await page.setViewportSize(viewport);
      await setTheme(page, theme);
      const file = test
        .info()
        .outputPath(`${name}-${viewport.width}x${viewport.height}-${theme}.png`);
      await page.screenshot({ path: file });
      await test.info().attach(`${name}-${viewport.width}-${theme}`, {
        path: file,
        contentType: "image/png",
      });
    }
  }
  await page.setViewportSize(VIEWPORTS[0]);
  await setTheme(page, "light");
}

async function openImport(page: Page, translations: TranslationsPage) {
  await openTranslations(page);
  await translations.expectPageLoaded();
  await translations.openImportExportMenu();
  await translations.openImportKeysModal();
  await expect(page.getByTestId("import-loading-open-review")).toBeHidden({ timeout: 30_000 });
}

async function chooseFile(page: Page, filePath: string) {
  await page.getByRole("button", { name: "Choose File" }).setInputFiles(filePath);
}

const settings = (page: Page) => page.getByRole("group", { name: "XLF settings" });
const languageField = (page: Page) => settings(page).getByRole("combobox", { name: "Language" });
const moduleField = (page: Page) => settings(page).getByRole("combobox", { name: "Module" });

async function pick(page: Page, field: ReturnType<typeof languageField>, option: string | RegExp) {
  await field.click();
  await page.getByRole("option", { name: option }).click();
}

/** Clicks Review changes and returns the preview request (its body names the uploaded file). */
async function review(page: Page, translations: TranslationsPage): Promise<Request> {
  const preview = page.waitForRequest((request) => isPreviewRequest(request), { timeout: 60_000 });
  await translations.clickReviewChanges();
  return preview;
}

async function expectReviewSummary(page: Page, text: string | RegExp) {
  await expect(page.getByTestId("import-review-xlf-summary")).toContainText(text, {
    timeout: 120_000,
  });
}

test.describe("Import and export keys as XLF (#416)", () => {
  test.describe.configure({ mode: "serial" });

  let api: LocalizationApi;
  let keys: BulkKeyApi;
  let reviews: ImportReviewApi;
  let defaultLanguage: Language;
  let other: { code: string; name: string };
  let addedLanguage = false;
  let moduleId = "";
  let uploadedXlfId = "";

  test.beforeAll(async ({ browser }) => {
    const page = await browser.newPage();
    try {
      api = await LocalizationApi.capture(page);
      keys = await BulkKeyApi.capture(page);
      reviews = new ImportReviewApi(keys);
      await reviews.cancelOpenReviews();
      const languages = await listLanguages(keys);
      defaultLanguage = languages.find((l) => l.isDefault)!;
      expect(defaultLanguage, "the project has a default language").toBeTruthy();
      other =
        defaultLanguage.languageCode === "en-GB"
          ? { code: "en-AU", name: "English (Australia)" }
          : { code: "en-GB", name: "English (United Kingdom)" };
      addedLanguage = await ensureLanguage(keys, other.code, other.name);
      other.name = (await listLanguages(keys)).find(
        (l) => l.languageCode === other.code,
      )!.languageName;
      for (const name of [MODULE, NEW_MODULE]) {
        const stale = await api.moduleId(name);
        if (stale) await api.deleteModule(stale);
      }
      moduleId = await api.createModule(MODULE);
    } finally {
      await page.close();
    }
  });

  test.afterAll(async ({ browser }) => {
    const page = await browser.newPage();
    try {
      const cleanupApi = await LocalizationApi.capture(page);
      const cleanupKeys = await BulkKeyApi.capture(page);
      await new ImportReviewApi(cleanupKeys).cancelOpenReviews();
      for (const name of [MODULE, NEW_MODULE]) {
        const id = await cleanupApi.moduleId(name);
        if (id) await cleanupApi.deleteModule(id);
      }
      if (addedLanguage) {
        await cleanupKeys.page.request.delete(
          `${cleanupKeys.base}/Language/Delete?${new URLSearchParams({ languageName: other.name }).toString()}`,
          { headers: cleanupKeys.headers },
        );
      }
    } finally {
      await page.close();
    }
  });

  /** The translation fixture under the other language's code (the file name is how it is detected). */
  const translationFile = () => {
    const target = test.info().outputPath(`messages.${other.code}.xlf`);
    fs.writeFileSync(
      target,
      fs
        .readFileSync(fixture("messages.en-GB.xlf"), "utf8")
        .replace('target-language="en-GB"', `target-language="${other.code}"`),
    );
    return target;
  };

  test("steps 1-3: a translation file is detected, reviewed and imported by unit id (H5-H12, C7, C8)", async ({
    page,
  }) => {
    test.setTimeout(600_000);
    const translations = new TranslationsPage(page);
    await openImport(page, translations);

    // Step 1 (H5, H6): the XLF chip, the settings, the detected language, no module, Review disabled.
    await expect(
      page.getByTestId("import-dropzone").getByText("XLF", { exact: true }),
    ).toBeVisible();
    await chooseFile(page, translationFile());
    await expect(settings(page)).toBeVisible();
    await expect(languageField(page)).toContainText(`(${other.code})`);
    await expect(moduleField(page)).toContainText("Select a module");
    await expect(translations.reviewChangesButton()).toBeDisabled();
    await screenshots(page, "import-xlf-detected-language");

    // Step 2 (H7, H8, C7): the module, Analysing file…, the summary line, 4 new and 1 blocked, the duplicate warning.
    await pick(page, moduleField(page), MODULE);
    const preview = await review(page, translations);
    const body = preview.postDataJSON() as Record<string, string>;
    expect(body).toEqual({ fileId: body.fileId, xlfLanguage: other.code, xlfModuleId: moduleId });
    uploadedXlfId = body.fileId;
    await expect(page.getByTestId("import-analysing")).toBeVisible();
    await expectReviewSummary(
      page,
      `XLF · Language: ${other.name} (${other.code}) · Module: ${MODULE}`,
    );
    await expect(page.getByTestId("import-review-summary")).toContainText("4 new");
    await expect(page.getByTestId("import-review-summary")).toContainText("1 blocked");
    await expect(page.getByTestId("import-review-warning")).toContainText("e2e.xlf.save");
    await screenshots(page, "import-xlf-review-summary");

    // Step 3 (H9-H12, C8): import, wait for the result, then read the keys.
    expect(await translations.importReviewedKeysIfAny()).toBe("started");
    await translations.expectImportResult();
    const stored = new Map<string, KeyWithFlag>();
    for (const name of KEYS) stored.set(name, (await api.findKey(name, moduleId)) as KeyWithFlag);
    const value = (name: string, culture: string) =>
      stored.get(name)?.resources?.find((r) => r.culture === culture)?.value;
    expect(value("e2e.xlf.hello", defaultLanguage.languageCode)).toBe(HELLO_SOURCE);
    expect(value("e2e.xlf.hello", other.code)).toBe(HELLO_TARGET);
    expect(value("e2e.xlf.welcome", other.code)).toBe("Welcome (GB)");
    expect(value("e2e.xlf.save", other.code)).toBe("Save (GB)");
    expect(value("e2e.xlf.welcome", defaultLanguage.languageCode)).toBe("Welcome");
    expect(stored.get("e2e.xlf.hello")?.isPartiallyTranslated).toBe(true);
    expect(value("e2e.xlf.cancel", other.code) ?? "").toBe("");
    // H11: each written key has its timeline row.
    const timeline = await page.request.get(
      `${keys.base}/Key/GetTimeline?${new URLSearchParams({ EntityId: stored.get("e2e.xlf.welcome")!.itemId, PageSize: "10", PageNumber: "1" }).toString()}`,
      { headers: keys.headers },
    );
    expect(timeline.ok()).toBe(true);
    expect(((await timeline.json()) as { totalCount: number }).totalCount).toBeGreaterThan(0);
  });

  test("step 4: the base file in the default language is all unchanged (H9, H14)", async ({
    page,
  }) => {
    test.setTimeout(300_000);
    const translations = new TranslationsPage(page);
    await openImport(page, translations);
    await chooseFile(page, fixture("messages.xlf"));
    await expect(languageField(page)).toContainText(`(${defaultLanguage.languageCode})`);
    await pick(page, moduleField(page), MODULE);
    await review(page, translations);
    await expectReviewSummary(page, `Module: ${MODULE}`);
    await expect(page.getByTestId("import-nothing-to-import")).toBeVisible();
    expect(await translations.importReviewedKeysIfAny()).toBe("nothing");
    await reviews.cancelOpenReviews();
  });

  test("steps 5-6: the XLF export is an Angular zip that imports back unchanged (H1-H3, H10, H14)", async ({
    page,
  }) => {
    test.setTimeout(600_000);
    const translations = new TranslationsPage(page);
    await openTranslations(page);
    await translations.openImportExportMenu();
    await translations.openExportKeysDialog();
    const dialog = new ExportKeysDialog(page);

    // Step 5 (H1): XLF after CSV, JSON by default, the helper line only with XLF.
    await dialog.chooseScope("Selected modules");
    await dialog.search.fill(MODULE);
    await dialog.tick(MODULE);
    await dialog.search.fill("");
    await dialog.next.click();
    await dialog.expectStep(2, "Languages");
    await dialog.chooseScope("Selected languages");
    await dialog.tick(codeLabel(defaultLanguage.languageCode));
    await dialog.tick(codeLabel(other.code));
    await dialog.next.click();
    await dialog.expectStep(3, "File");
    for (const format of ["JSON", "XLSX", "CSV", "XLF"]) {
      await expect(dialog.dialog.getByRole("radio", { name: format, exact: true })).toBeVisible();
    }
    await expect(dialog.dialog.getByRole("radio", { name: "JSON" })).toBeChecked();
    await expect(page.getByTestId("export-xlf-help")).toBeHidden();
    await dialog.chooseFormat("XLF");
    await expect(page.getByTestId("export-xlf-help")).toHaveText(
      "A zip with one XLIFF 1.2 file per language, named messages.{code}.xlf.",
    );
    await screenshots(page, "export-xlf-file-step");
    const queued = page.waitForResponse(
      (r) => r.url().includes("/Key/UilmExport") && r.request().method() === "POST",
    );
    await dialog.export();
    const started = (await (await queued).json()) as { fileId: string; fileName: string };
    expect(started.fileName).toMatch(/^uilm_xlf_\d{14}\.zip$/);

    // H2, H3, H10: the tracked export and its entries.
    const record = await api.waitForUilmExport(started.fileId);
    expect(record.status).toBe("Ready");
    const tenantId = await page.evaluate(() => {
      for (let i = 0; i < localStorage.length; i++) {
        const raw = localStorage.getItem(localStorage.key(i) ?? "") ?? "";
        if (!raw.includes("selectedProject")) continue;
        try {
          return (JSON.parse(raw) as { state?: { selectedProject?: { tenantId?: string } } }).state
            ?.selectedProject?.tenantId;
        } catch {
          // not JSON
        }
      }
      return undefined;
    });
    const zip = await page.request.get(await api.exportDownloadUrl(started.fileId, tenantId ?? ""));
    expect(zip.status()).toBe(200);
    const entries = zipTextEntries(await zip.body());
    const names = entryNames([defaultLanguage.languageCode, other.code]);
    expect([...entries.keys()].sort()).toEqual([...names.values()].sort());
    const otherEntry = entries.get(names.get(other.code)!)!;
    expect(otherEntry).toContain(`original="${MODULE}"`);
    expect(otherEntry).toContain('<trans-unit id="e2e.xlf.welcome" resname="e2e.xlf.welcome">');
    expect(otherEntry).toMatch(
      /<trans-unit id="e2e\.xlf\.welcome" resname="e2e\.xlf\.welcome">\s*<source>Welcome<\/source>\s*<target state="translated">Welcome \(GB\)<\/target>/,
    );
    expect(otherEntry).toContain('<x id="INTERPOLATION" equiv-text="{{ name }}" />');
    expect(otherEntry).not.toContain("&lt;x");

    // Step 6 (H14): the exported file imports back with every key unchanged.
    const exported = test.info().outputPath(names.get(other.code)!);
    fs.writeFileSync(exported, otherEntry);
    await page.keyboard.press("Escape");
    const translationsAgain = new TranslationsPage(page);
    await openImport(page, translationsAgain);
    await chooseFile(page, exported);
    await expect(languageField(page)).toContainText(`(${other.code})`);
    await pick(page, moduleField(page), MODULE);
    await review(page, translationsAgain);
    await expectReviewSummary(page, `Module: ${MODULE}`);
    await expect(page.getByTestId("import-review-summary")).toContainText("4 unchanged");
    await expect(page.getByTestId("import-nothing-to-import")).toBeVisible();
    await reviews.cancelOpenReviews();
  });

  test("step 7: unknown language, XLIFF 2.0, DOCTYPE and broken XML (H6, C2-C4, C18)", async ({
    page,
  }) => {
    test.setTimeout(600_000);
    const translations = new TranslationsPage(page);
    await openImport(page, translations);

    await chooseFile(page, fixture("unknownlang.xlf"));
    await expect(languageField(page)).toContainText("Select a language");
    await pick(page, moduleField(page), MODULE);
    await expect(translations.reviewChangesButton()).toBeDisabled();
    await screenshots(page, "import-xlf-empty-language");

    for (const [file, message] of [
      ["v2.xlf", "Only XLIFF 1.2 files can be imported."],
      ["doctype.xlf", "The file must not contain a DOCTYPE."],
      ["broken.xlf", /The file is not valid XML \(line \d+, position \d+\)\./],
    ] as const) {
      await page.getByRole("button", { name: /^Remove / }).click();
      await chooseFile(page, fixture(file));
      await pick(page, languageField(page), codeLabel(defaultLanguage.languageCode));
      await pick(page, moduleField(page), MODULE);
      await review(page, translations);
      await translations.expectFileError(message);
      await expect(page.getByTestId("import-chosen-file")).toContainText(file);
      await expect(languageField(page)).toContainText(`(${defaultLanguage.languageCode})`);
      await expect(moduleField(page)).toContainText(MODULE);
    }
    await reviews.cancelOpenReviews();
  });

  test("step 8: the API refuses wrong XLF settings and a direct XLF import (C1, C9)", async () => {
    expect(uploadedXlfId, "step 2 uploaded the translation file").not.toBe("");
    const noLanguage = await reviews.previewWith({ fileId: uploadedXlfId, xlfModuleId: moduleId });
    expect(noLanguage.status).toBe(400);
    expect(noLanguage.body.errors).toEqual({ XlfLanguage: "XLF_LANGUAGE_REQUIRED" });

    const bothModules = await reviews.previewWith({
      fileId: uploadedXlfId,
      xlfLanguage: other.code,
      xlfModuleId: moduleId,
      xlfNewModuleName: NEW_MODULE,
    });
    expect(bothModules.status).toBe(400);
    expect(bothModules.body.errors).toEqual({ XlfModule: "INVALID_REQUEST" });

    const direct = await reviews.directImport(uploadedXlfId);
    expect(direct.status).toBe(400);
    expect(direct.body.errors).toEqual({ FileId: "XLF_REVIEW_REQUIRED" });
    expect(await api.moduleId(NEW_MODULE)).toBeUndefined();
  });

  test("step 9: a new module is shown as new and created on import (H13)", async ({ page }) => {
    test.setTimeout(600_000);
    const translations = new TranslationsPage(page);
    await openImport(page, translations);
    await chooseFile(page, fixture("messages.xlf"));
    await pick(page, moduleField(page), "New module…");
    const name = settings(page).getByRole("textbox", { name: "Module name" });
    await name.fill("m".repeat(51));
    await expect(page.getByTestId("import-xlf-module-name-error")).toBeVisible();
    await screenshots(page, "import-xlf-field-error");
    await name.fill(NEW_MODULE);
    await screenshots(page, "import-xlf-new-module");
    await review(page, translations);
    await expectReviewSummary(page, `Module: ${NEW_MODULE} (new)`);
    expect(await translations.importReviewedKeysIfAny()).toBe("started");
    await translations.expectImportResult();
    await expect.poll(async () => api.moduleId(NEW_MODULE), { timeout: 60_000 }).toBeTruthy();
  });

  test("step 10: replacing the .xlf by a JSON file hides the settings and sends no xlf fields (C16)", async ({
    page,
  }) => {
    test.setTimeout(300_000);
    const translations = new TranslationsPage(page);
    await openImport(page, translations);
    await chooseFile(page, fixture("messages.xlf"));
    await expect(settings(page)).toBeVisible();
    await page.getByRole("button", { name: "Remove messages.xlf" }).click();
    await chooseFile(page, JSON_FIXTURE);
    await expect(page.getByTestId("import-xlf-settings")).toBeHidden();
    const preview = await review(page, translations);
    expect(Object.keys(preview.postDataJSON() as object)).toEqual(["fileId"]);
    await reviews.cancelOpenReviews();
  });
});

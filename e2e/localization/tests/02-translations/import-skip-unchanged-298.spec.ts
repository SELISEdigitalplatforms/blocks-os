import fs from "fs";
import { randomUUID } from "crypto";
import type { Page, Request } from "@playwright/test";
import { test, expect } from "../../support/test-base";
import { BulkKeyApi } from "../../support/bulk-key-api";
import { ImportReviewApi } from "../../support/import-review-api";
import {
  type ApiKey,
  LocalizationApi,
  TranslationsPage,
} from "../../support/pages/translations.page";
import { openTranslations } from "../../support/localization-helpers";

// blocks-os-net-react#304 (story #298, Phase 1 of 2), spec §10: the import writes only new and changed keys,
// a length-only difference is a change, and an import that changes nothing leaves one "UilmImport.NoChange"
// timeline row that the console shows as "Imported by …, no key changes". Runs on dev after the merge, on the
// e2e Localization project; the second language is read from the project, so no language is hard-coded here.

const isPreview = (request: Request) =>
  request.url().endsWith("/Key/UilmImportPreview") && request.method() === "POST";

interface TimelineOperation {
  operationId: string;
  logFrom: string | null;
  createDate: string;
  affectedKeysCount: number;
}

async function chooseFile(page: Page, filePath: string) {
  await page.getByRole("button", { name: "Choose File" }).setInputFiles(filePath);
}

async function openWizard(page: Page, translations: TranslationsPage) {
  await openTranslations(page);
  await translations.expectPageLoaded();
  await translations.openImportExportMenu();
  await translations.openImportKeysModal();
}

async function reviewFile(page: Page, translations: TranslationsPage, filePath: string) {
  await openWizard(page, translations);
  await chooseFile(page, filePath);
  await translations.clickReviewChanges();
  await translations.expectReviewLoaded();
}

/** The import operations of the timeline since `since` (GetLocalizationTimeline, newest first). */
async function importOperations(
  api: BulkKeyApi,
  since: string,
  logFrom: string,
): Promise<TimelineOperation[]> {
  const query = new URLSearchParams({
    PageSize: "50",
    PageNumber: "1",
    "CreateDateRange.StartDate": since,
  });
  query.append("LogFromValues", logFrom);
  const response = await api.page.request.get(`${api.base}/Key/GetLocalizationTimeline?${query}`, {
    headers: api.headers,
  });
  expect(response.status(), `GetLocalizationTimeline ${query}`).toBe(200);
  return ((await response.json()) as { operations: TimelineOperation[] }).operations ?? [];
}

/** A window start 30 s back, so a server clock slightly ahead of this host still falls inside it. */
const since = () => new Date(Date.now() - 30_000).toISOString();

async function lastUpdates(api: LocalizationApi, moduleId: string, names: string[]) {
  const updates: Record<string, string | undefined> = {};
  for (const name of names) updates[name] = (await api.findKey(name, moduleId))?.lastUpdateDate;
  return updates;
}

test.describe("Import skips unchanged keys (#304)", () => {
  test("skip unchanged, no-change row, timeline entry and length-only change", async ({ page }) => {
    test.setTimeout(600_000);
    await page.setViewportSize({ width: 1440, height: 900 });
    const translations = new TranslationsPage(page);
    const api = await LocalizationApi.capture(page);
    const raw = await BulkKeyApi.capture(page);
    const moduleName = `e2e-import-298-${Date.now()}`;
    const names = ["k1", "k2", "k3"];
    const english = "en-US";
    const other = (await api.languages())
      .map((l) => l.languageCode)
      .find((code) => code !== english);
    expect(other, "the e2e project has a second language").toBeTruthy();
    const second = other!;

    const previews: Request[] = [];
    page.on("request", (request) => {
      if (isPreview(request)) previews.push(request);
    });

    const moduleId = await api.createModule(moduleName);
    try {
      const keys: Record<string, ApiKey> = {};
      await test.step("1. Setup: module and keys k1..k3 in both languages", async () => {
        for (const name of names) {
          await api.createKey({
            keyName: name,
            moduleId,
            culture: english,
            value: `${name} text`,
            translations: [{ culture: second, value: `${name} other` }],
          });
          keys[name] = (await api.findKey(name, moduleId))!;
          expect(keys[name].lastUpdateDate, `${name} has a lastUpdateDate`).toBeTruthy();
        }
      });

      const file = test.info().outputPath("k2-edited.json");
      fs.writeFileSync(
        file,
        JSON.stringify(
          names.map((name) => ({
            Module: moduleName,
            KeyName: name,
            Resources: [
              { Culture: english, Value: `${name} text` },
              { Culture: second, Value: name === "k2" ? "k2 other edited" : `${name} other` },
            ],
          })),
        ),
      );

      await test.step("2. Wizard writes only the changed key (H2, H1, C3)", async () => {
        const started = since();
        const before = await lastUpdates(api, moduleId, names);
        await reviewFile(page, translations, file);
        // H2: the review counts 1 changed and 2 unchanged keys.
        await expect(page.getByTestId("import-review-summary")).toContainText("1 changed");
        await expect(page.getByTestId("import-review-summary")).toContainText("2 unchanged");
        expect(await translations.importReviewedKeysIfAny()).toBe("started");
        await translations.expectImportResult();
        // H3: the outcome reports 1 updated, 2 unchanged.
        await expect(page.getByTestId("import-result-updated")).toContainText("1");
        await expect(page.getByTestId("import-result-unchanged")).toContainText("2");
        await translations.closeImportDialogFooter();

        // H1/H2: the unchanged keys keep their lastUpdateDate; only k2 is newer.
        const after = await lastUpdates(api, moduleId, names);
        expect(after.k1).toBe(before.k1);
        expect(after.k3).toBe(before.k3);
        expect(Date.parse(after.k2!)).toBeGreaterThan(Date.parse(before.k2!));
        // H1: one import operation with one Update row.
        await expect
          .poll(async () => (await importOperations(raw, started, "UilmImport.Update")).length, {
            timeout: 60_000,
          })
          .toBe(1);
        const [operation] = await importOperations(raw, started, "UilmImport.Update");
        expect(operation.affectedKeysCount).toBe(1);

        // C3: the same file again has nothing to import.
        await reviewFile(page, translations, file);
        await expect(page.getByTestId("import-review-summary")).toContainText("3 unchanged");
        await expect(translations.importSubmitButton()).toHaveText("Nothing to import");
        await expect(translations.importSubmitButton()).toBeDisabled();
        await translations.closeImportDialogFooter();
        // #305: the unapplied review stays open and would reopen with the dialog; end it.
        await new ImportReviewApi(raw).cancelOpenReviews();
      });

      await test.step("3. Legacy body import of an unchanged file leaves one no-change row (H6, C9)", async () => {
        const started = since();
        const before = await lastUpdates(api, moduleId, names);
        const { fileId } = previews.at(-1)!.postDataJSON() as { fileId: string };
        expect(fileId).toBeTruthy();
        // C9: the legacy body (no ReviewId) is accepted as before.
        const response = await page.request.post(`${raw.base}/Key/UilmImport`, {
          headers: raw.headers,
          data: { fileId, messageCoRelationId: randomUUID() },
        });
        expect(response.status()).toBe(200);
        // H6: exactly one UilmImport.NoChange operation with one row.
        await expect
          .poll(async () => (await importOperations(raw, started, "UilmImport.NoChange")).length, {
            timeout: 120_000,
            intervals: [5_000],
          })
          .toBe(1);
        const [operation] = await importOperations(raw, started, "UilmImport.NoChange");
        expect(operation.affectedKeysCount).toBe(1);
        // H6/R2: no key was written.
        expect(await lastUpdates(api, moduleId, names)).toEqual(before);
      });

      await test.step("4. Timeline entry and detail (H7)", async () => {
        await openTranslations(page);
        await translations.expectPageLoaded();
        await translations.switchToHistoryTab();
        const entry = page.getByRole("button", { name: /no key changes/ }).first();
        await expect(entry).toBeVisible({ timeout: 30_000 });
        // H7: "Imported by {user}, no key changes", without a count badge.
        await expect(entry).toContainText(/Imported by .+, no key changes/);
        await expect(entry).not.toContainText(/\d+ keys?\b/);
        await entry.click();
        const dialog = page.getByRole("dialog");
        await expect(dialog.getByText("No key changes", { exact: true })).toBeVisible();
        await expect(dialog.getByText("This import changed no keys.")).toBeVisible();
        await test.info().attach("timeline-no-change-1440", {
          body: await page.screenshot(),
          contentType: "image/png",
        });
        await page.keyboard.press("Escape");
      });

      await test.step("5. A length-only change is changed and written (H4, H5)", async () => {
        const k1 = (await api.findKey("k1", moduleId))!;
        const stored = k1.resources!.find((r) => r.culture === english) as {
          value: string;
          characterLength?: number;
        };
        const value = stored.value;
        // H4: a length that differs from the stored one whatever it is.
        const length = Math.max(stored.characterLength ?? 0, value.length) + 5;
        const csv = test.info().outputPath("k1-length.csv");
        fs.writeFileSync(
          csv,
          `KeyName,Module,ItemId,ModuleId,${english},${english}_CharacterLength\n` +
            `k1,${moduleName},${k1.itemId},${moduleId},${value},${length}\n`,
        );
        await reviewFile(page, translations, csv);
        // H4: the key is changed although its value is equal.
        await expect(page.getByTestId("import-review-summary")).toContainText("1 changed");
        const row = translations.reviewKeyRows().first();
        await expect(row).toContainText(`${moduleName} · k1`);
        // H5: the review explains the change.
        await expect(row).toContainText("Only the character length changes.");
        expect(await translations.importReviewedKeysIfAny()).toBe("started");
        await translations.expectImportResult();
        await expect(page.getByTestId("import-result-updated")).toContainText("1");
        await translations.closeImportDialogFooter();
      });
    } finally {
      await test.step("6. Cleanup", async () => {
        await new ImportReviewApi(raw).cancelOpenReviews();
        await api.deleteModule(moduleId);
      });
    }
  });
});

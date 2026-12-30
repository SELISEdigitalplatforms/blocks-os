import fs from "fs";
import path from "path";
import type { Page, Request } from "@playwright/test";
import { test, expect } from "../../support/test-base";
import { LocalizationApi, TranslationsPage } from "../../support/pages/translations.page";
import { openTranslations } from "../../support/localization-helpers";
import { BulkKeyApi } from "../../support/bulk-key-api";
import {
  ImportReviewApi,
  holdReviewStatus,
  isPresignRequest,
  isPreviewRequest,
  readImportFileLimit,
} from "../../support/import-review-api";
import { writeTooManyKeysFile } from "../../test-data/import-wizard/generate-too-many";

// The step-wise "Import keys" wizard (SPEC21) against the deployed API with SPEC20: Choose file → Review
// changes → Done. SPEC30 adds one dialog width for every step, module badges in their Translations-list
// colours, and field focus rings that are flush, keyboard-only and never clipped. The project is the e2e
// Localization project (languages en-US and de-DE). Fixtures live in test-data/import-wizard; the
// 50,001-key file is generated at run time.
//
// Since blocks-os-net-react#305 the worker analyses the file in the background: Review answers
// "analysing", the dialog shows "Analysing file…" and then the review. Reopening the dialog shows the
// account's newest open review (D17), so every step that reopens it first ends the review it left open
// (imported, or cancelled through UilmImportOpenReview → UilmImportCancelReview).

const FIXTURES = path.resolve(__dirname, "../../test-data/import-wizard");
const fixture = (name: string) => path.join(FIXTURES, name);
const MODULE = "e2e-import-wizard";
const NEW_MODULE = "e2e-import-wizard-app";

const isPreview = isPreviewRequest;
const isPresign = isPresignRequest;
const isImport = (request: Request) =>
  request.url().endsWith("/Key/UilmImport") && request.method() === "POST";

async function chooseFile(page: Page, filePath: string) {
  await page.getByRole("button", { name: "Choose File" }).setInputFiles(filePath);
}

/** Drops files on the dropzone as a drag and drop would (the file input itself takes one file). */
async function dropFiles(page: Page, files: { name: string; type: string; content: string }[]) {
  const dataTransfer = await page.evaluateHandle((items) => {
    const transfer = new DataTransfer();
    for (const item of items)
      transfer.items.add(new File([item.content], item.name, { type: item.type }));
    return transfer;
  }, files);
  const zone = page.getByTestId("import-keys-dialog").locator("[role=presentation]").first();
  await zone.dispatchEvent("dragenter", { dataTransfer });
  await zone.dispatchEvent("drop", { dataTransfer });
}

async function openWizard(page: Page, translations: TranslationsPage) {
  await openTranslations(page);
  await translations.expectPageLoaded();
  await translations.openImportExportMenu();
  await translations.openImportKeysModal();
}

// SPEC30 H1: one dialog width for every step. Drift 14a94f4e (900px) then 496cf731 (SPEC31 items 1-3, 760px):
// the width is now `min(96vw, 760px)` (was 1100px).
const DIALOG_MAX_WIDTH = 760;
const DIALOG_WIDTH_CLASS = /w-\[min\(96vw,760px\)\]/;

/**
 * SPEC30 H1/H2: every step has the same frame, DIALOG_MAX_WIDTH wide (at most 96vw) and centred. Polled so the
 * dialog's open animation (zoom-in-95) has settled.
 */
async function expectStableFrame(page: Page, translations: TranslationsPage) {
  const viewport = page.viewportSize()!;
  const width = Math.min(viewport.width * 0.96, DIALOG_MAX_WIDTH);
  const frame = async () =>
    (await translations.importDialog().boundingBox()) ?? { x: -1, width: -1 };
  await expect.poll(async () => Math.abs((await frame()).width - width)).toBeLessThanOrEqual(1);
  await expect
    .poll(async () => Math.abs((await frame()).x - (viewport.width - width) / 2))
    .toBeLessThanOrEqual(1);
}

/** Whether the element matches :focus-visible, and the widest ring (box-shadow spread) it draws, in px. */
async function focusRing(locator: ReturnType<Page["locator"]>) {
  return locator.evaluate((element) => {
    const shadow = getComputedStyle(element).boxShadow;
    const spreads = [
      ...shadow.matchAll(/(-?[\d.]+)px\s+(-?[\d.]+)px\s+(-?[\d.]+)px\s+(-?[\d.]+)px/g),
    ].map((match) => Number(match[4]));
    return {
      visible: element.matches(":focus-visible"),
      ring: shadow === "none" ? 0 : Math.max(0, ...spreads),
    };
  });
}

const backgroundOf = (locator: ReturnType<Page["locator"]>) =>
  locator.evaluate((element) => getComputedStyle(element).backgroundColor);

async function screenshot(page: Page, name: string) {
  await test.info().attach(name, { body: await page.screenshot(), contentType: "image/png" });
}

/** Removes the modules this spec creates, whatever state an earlier run left. */
async function cleanUp(api: LocalizationApi) {
  for (const name of [MODULE, NEW_MODULE]) {
    const id = await api.moduleId(name);
    if (id) await api.deleteModule(id);
  }
}

test.describe("Import keys wizard", () => {
  test("choose file → review changes → done, with refusals and a stale review", async ({
    page,
  }) => {
    test.setTimeout(600_000);
    const translations = new TranslationsPage(page);
    const api = await LocalizationApi.capture(page);
    const reviews = new ImportReviewApi(await BulkKeyApi.capture(page));
    await reviews.cancelOpenReviews();
    await cleanUp(api);

    const languages = (await api.languages()).map((language) => language.languageCode);
    const moduleId = await api.createModule(MODULE);
    await api.createKey({
      keyName: "btn.save",
      moduleId,
      culture: "en-US",
      value: "Save",
      translations: [{ culture: "de-DE", value: "Speichern" }],
    });

    const presigns: Request[] = [];
    const previews: Request[] = [];
    page.on("request", (request) => {
      if (isPresign(request)) presigns.push(request);
      if (isPreview(request)) previews.push(request);
    });

    try {
      let moduleColour = "";
      await test.step("1. Step 0 (H1, H11; SPEC30 H1; #305 H10)", async () => {
        await page.setViewportSize({ width: 1440, height: 900 });
        const limit = await readImportFileLimit(page, async () => {
          await openTranslations(page);
          await translations.expectPageLoaded();
          // SPEC30 H4: the module's badge colour in the Translations list, compared on the review below.
          await translations.searchKeys("btn.save");
          const listBadge = page.locator("table").getByText(MODULE, { exact: true }).first();
          await expect(listBadge).toBeVisible({ timeout: 30_000 });
          moduleColour = await backgroundOf(listBadge);
          await translations.clearSearch();
          await translations.openImportExportMenu();
          await translations.openImportKeysModal();
        });
        const dialog = translations.importDialog();
        await expect(dialog).toHaveClass(DIALOG_WIDTH_CLASS);
        await expect(dialog).not.toHaveClass(/sm:max-w-\[640px\]/);
        await expectStableFrame(page, translations);
        await expect(page.getByRole("listitem").filter({ hasText: "Choose file" })).toHaveAttribute(
          "aria-current",
          "step",
        );
        await expect(page.getByTestId("import-format-note")).toBeVisible();
        await expect(page.getByText(limit.limitLine)).toBeVisible();
        await expect(translations.reviewChangesButton()).toBeDisabled();
        await screenshot(page, "step0-empty-1440");
      });

      await test.step("2. Refused files never upload (C1)", async () => {
        await chooseFile(page, fixture("notes.txt"));
        await expect(page.getByText(/file type/i).first()).toBeVisible();
        await dropFiles(page, [
          { name: "a.json", type: "application/json", content: "[]" },
          { name: "b.csv", type: "text/csv", content: "ItemId" },
        ]);
        await expect(page.getByText(/too many files/i).first()).toBeVisible();
        await expect(translations.reviewChangesButton()).toBeDisabled();
        expect(presigns).toHaveLength(0);
      });

      await test.step("3. Missing columns inline after the analysis (C2; #305 C2)", async () => {
        await chooseFile(page, fixture("bad-columns.csv"));
        await translations.clickReviewChanges();
        await translations.expectFileError("missing required columns");
        await expect(page.getByTestId("import-file-error")).toContainText("KeyName");
        await expect(page.getByText("bad-columns.csv", { exact: true })).toBeVisible();
        await screenshot(page, "step0-file-error-1440");
      });

      await test.step("4. Too many keys inline (C2; #305 C1)", async () => {
        const tooMany = writeTooManyKeysFile(test.info().outputPath("too-many.csv"), MODULE);
        await translations.removeUploadedFile();
        await chooseFile(page, tooMany);
        await translations.clickReviewChanges();
        await translations.expectFileError("more than 50,000 keys");
      });

      await test.step("5. Review mixed.json (H2, H3, H4, C13, C14; #305 H1, H3)", async () => {
        await translations.removeUploadedFile();
        await chooseFile(page, fixture("mixed.json"));
        // The status reads are held so "Analysing file…" stays on screen while it is checked.
        const held = await holdReviewStatus(page);
        try {
          const previewAnswer = page.waitForResponse((response) => isPreview(response.request()));
          await translations.clickReviewChanges();
          const answer = (await (await previewAnswer).json()) as { status?: string };
          expect(answer.status).toBe("analysing");
          await expect(page.getByTestId("import-analysing")).toContainText("Analysing file…");
          await expect(page.getByTestId("import-analysing-file")).toHaveText("mixed.json");
        } finally {
          await held.release();
        }
        await translations.expectReviewLoaded();
        await expect(translations.importDialog()).toHaveClass(DIALOG_WIDTH_CLASS);
        await expectStableFrame(page, translations);
        await expect(page.getByTestId("import-review-file-name")).toHaveText("mixed.json");
        await expect(page.getByTestId("import-review-summary")).toHaveText(
          "3 keys: 1 new, 1 changed, 1 blocked 1 new module.",
        );
        if (!languages.includes("it-IT")) {
          await expect(page.getByTestId("import-review-warning")).toContainText("it-IT");
        }
        await expect(page.getByTestId("import-review-module")).toHaveCount(2);
        await expect(page.getByRole("combobox", { name: "Status" })).toHaveText("Changed");
        const row = translations.reviewKeyRows().first();
        await expect(row).toContainText(`${MODULE} · btn.save`);
        await expect(row).toContainText("Speichern");
        await expect(row).toContainText("Sichern");
        await expect(row).toContainText("de-DE");

        // SPEC30 H4, H5, H7: badges in the Translations-list colour, a new module outlined, keys in primary.
        const badges = page
          .getByTestId("import-review-modules")
          .getByTestId("import-review-module-badge");
        const existing = badges.filter({ hasText: new RegExp(`^${MODULE}$`) });
        const created = badges.filter({ hasText: new RegExp(`^${NEW_MODULE}$`) });
        expect(await backgroundOf(existing)).toBe(moduleColour);
        await expect(created).toHaveClass(/border-dashed/);
        await expect(
          page
            .getByTestId("import-review-module")
            .filter({ has: created })
            .getByTestId("import-status-chip"),
        ).toHaveText("New");
        expect(await backgroundOf(row.getByTestId("import-review-module-badge"))).toBe(
          moduleColour,
        );
        await expect(row.getByTestId("import-review-key-name")).toHaveText("btn.save");
        await expect(row.getByTestId("import-review-key-name")).toHaveClass(/text-primary/);
        await expect(translations.importSubmitButton()).toHaveText("Import 2 keys");

        for (const viewport of [
          { width: 1440, height: 900 },
          { width: 1024, height: 768 },
          { width: 375, height: 812 },
        ]) {
          await page.setViewportSize(viewport);
          const scrolls = await page.evaluate(
            () => document.documentElement.scrollWidth > document.documentElement.clientWidth,
          );
          expect(scrolls, `no horizontal page scroll at ${viewport.width}px`).toBe(false);
          await screenshot(page, `step1-mixed-${viewport.width}`);
        }
        await page.setViewportSize({ width: 1440, height: 900 });
      });

      await test.step("6. Filters, search and paging (H5, H12)", async () => {
        await translations.filterReviewByStatus("All");
        await expect(translations.reviewKeyRows()).toHaveCount(3);
        await translations.filterReviewByModule(NEW_MODULE);
        await expect(translations.reviewKeyRows()).toHaveCount(1);
        await translations.filterReviewByModule("All modules");
        await translations.searchReview("btn");
        await expect(translations.reviewKeyRows()).toHaveCount(1);
        await translations.searchReview("");
        await expect(translations.reviewKeyRows()).toHaveCount(3);
      });

      await test.step("6a. Field focus is flush, keyboard-only and unclipped (SPEC30 H14, H15, C15, C16)", async () => {
        const status = page.getByRole("combobox", { name: "Status" });
        const moduleFilter = page.getByRole("combobox", { name: "Module" });
        const search = page.getByRole("textbox", { name: "Search keys" });

        for (const theme of ["light", "dark"] as const) {
          await page.evaluate(
            (dark) => document.documentElement.classList.toggle("dark", dark),
            theme === "dark",
          );

          // A mouse pick leaves no ring behind (C15).
          await translations.filterReviewByStatus("All");
          await expect(status).toBeFocused();
          expect(await focusRing(status)).toEqual({ visible: false, ring: 0 });
          await screenshot(page, `step1-status-after-mouse-pick-${theme}-1440`);

          // Keyboard focus shows a flush 2px ring: no 2px offset band (H14).
          await page.keyboard.press("Shift+Tab");
          await page.keyboard.press("Tab");
          await expect(status).toBeFocused();
          expect(await focusRing(status)).toEqual({ visible: true, ring: 2 });
          // The ring's outer edge stays inside the review step's scroll box (C16).
          const statusBox = (await status.boundingBox())!;
          const stepBox = (await page.getByTestId("import-review-step").boundingBox())!;
          expect(statusBox.x - 2).toBeGreaterThanOrEqual(stepBox.x);
          await screenshot(page, `step1-status-keyboard-focus-${theme}-1440`);

          // An open list marks its trigger with the primary border (H15); the ring returns on close (H14).
          await page.keyboard.press("Tab");
          await expect(moduleFilter).toBeFocused();
          expect(await focusRing(moduleFilter)).toEqual({ visible: true, ring: 2 });
          const closedBorder = await moduleFilter.evaluate(
            (el) => getComputedStyle(el).borderColor,
          );
          await page.keyboard.press("Enter");
          await expect(moduleFilter).toHaveAttribute("data-state", "open");
          expect(await moduleFilter.evaluate((el) => getComputedStyle(el).borderColor)).not.toBe(
            closedBorder,
          );
          await page.keyboard.press("Escape");
          await expect(moduleFilter).toHaveAttribute("data-state", "closed");
          await expect(moduleFilter).toBeFocused();

          await page.keyboard.press("Tab");
          await expect(search).toBeFocused();
          expect((await focusRing(search)).ring).toBe(2);
          await screenshot(page, `step1-review-${theme}-1440`);
        }
        await page.evaluate(() => document.documentElement.classList.remove("dark"));
        await expect(translations.reviewKeyRows()).toHaveCount(3);
      });

      await test.step("7. Back keeps the file and does not upload again (H6, C13)", async () => {
        const uploadsBefore = presigns.length;
        const timings: number[] = [];
        for (let run = 0; run < 10; run += 1) {
          const started = Date.now();
          await translations.importDialog().getByRole("button", { name: "Back" }).click();
          await expect(translations.stepHeading()).toBeFocused();
          timings.push(Date.now() - started);
          await expectStableFrame(page, translations); // SPEC30 H2: Back does not resize the dialog.
          await expect(page.getByText("mixed.json", { exact: true })).toBeVisible();
          await translations.clickReviewChanges();
          await translations.expectReviewLoaded();
        }
        test.info().annotations.push({
          type: "C13 step change (ms, max of 10)",
          description: String(Math.max(...timings)),
        });
        expect(Math.max(...timings)).toBeLessThanOrEqual(200);
        expect(presigns).toHaveLength(uploadsBefore);
      });

      await test.step("8. A key edited after the review → toast and re-review (C4)", async () => {
        const key = await api.findKey("btn.save", moduleId);
        expect(key).toBeTruthy();
        await api.updateKey(key!, {
          resources: [
            { culture: "en-US", value: "Save" },
            { culture: "de-DE", value: "Speichern!" },
          ],
        });
        const previewsBefore = previews.length;
        await translations.importSubmitButton().click();
        await expect(
          page.getByText(
            "Keys or the file changed after your review. The review has been updated.",
          ),
        ).toBeVisible({ timeout: 30_000 });
        await expect.poll(() => previews.length).toBeGreaterThan(previewsBefore);
        // The new review is analysed again (#305) before its summary shows.
        await translations.expectReviewLoaded();
      });

      await test.step("9. Import → Done with the result (H7, H8)", async () => {
        const importRequest = page.waitForRequest(isImport);
        await translations.importSubmitButton().click();
        const body = (await importRequest).postDataJSON() as Record<string, string>;
        expect(body).toEqual(
          expect.objectContaining({
            reviewId: expect.any(String),
            contentHash: expect.any(String),
            reviewFingerprint: expect.any(String),
            messageCoRelationId: expect.any(String),
          }),
        );
        await translations.expectImportResult();
        await expectStableFrame(page, translations); // SPEC30 H2: Done keeps the frame.
        await expect(page.getByTestId("import-result-created")).toContainText("1");
        await expect(page.getByTestId("import-result-updated")).toContainText("1");
        await expect(page.getByTestId("import-result-new-modules")).toContainText("1");
        await screenshot(page, "step2-success-1440");
        await translations.closeImportDialogFooter();
        await expect.poll(() => api.moduleId(NEW_MODULE), { timeout: 60_000 }).toBeTruthy();
      });

      await test.step("10. All-unchanged XLSX → Nothing to import (C6)", async () => {
        await openWizard(page, translations);
        await chooseFile(page, fixture("unchanged.xlsx"));
        await translations.clickReviewChanges();
        await translations.expectReviewLoaded();
        await expect(page.getByTestId("import-nothing-to-import")).toBeVisible();
        await expect(translations.importSubmitButton()).toBeDisabled();
        await expect(translations.importSubmitButton()).toHaveText("Nothing to import");
        await screenshot(page, "step1-nothing-1440");
        await translations.closeImportDialogFooter();
        // Nothing to import leaves the review open; step 11 expects the empty file step.
        await reviews.cancelOpenReviews();
      });

      await test.step("11. Update-only import, dialog closed at once → page completion (H9)", async () => {
        const updateOnly = test.info().outputPath("update-only.json");
        fs.writeFileSync(
          updateOnly,
          JSON.stringify([
            {
              Module: MODULE,
              KeyName: "btn.save",
              Resources: [{ Culture: "de-DE", Value: `Sichern ${Date.now()}` }],
            },
          ]),
        );
        await openWizard(page, translations);
        await chooseFile(page, updateOnly);
        await translations.clickReviewChanges();
        await translations.expectReviewLoaded();
        expect(await translations.importReviewedKeysIfAny()).toBe("started");
        await translations.closeImportDialogFooter();
        await expect(page.getByText("Import complete")).toBeVisible({ timeout: 120_000 });
      });

      await test.step("12. Keyboard pass (H13)", async () => {
        await openWizard(page, translations);
        await page.keyboard.press("Tab");
        const focused = await page.evaluate(() => document.activeElement?.tagName ?? "");
        expect(focused).not.toBe("BODY");
        await chooseFile(page, fixture("mixed.json"));
        await translations.reviewChangesButton().focus();
        await page.keyboard.press("Enter");
        await translations.expectReviewLoaded();
        await page.keyboard.press("Tab");
        await expect(page.locator(":focus")).toBeVisible();
        await expect(
          page.getByRole("listitem").filter({ hasText: "Review changes" }),
        ).toHaveAttribute("aria-current", "step");
        await page.keyboard.press("Escape");
      });
    } finally {
      await test.step("14. Cleanup", async () => {
        // Later specs open the dialog on the empty file step (#305 §10).
        await reviews.cancelOpenReviews();
        await cleanUp(api);
      });
    }
  });
});

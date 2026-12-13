import fs from "fs";
import path from "path";
import type { Page, Request } from "@playwright/test";
import { test, expect } from "../../support/test-base";
import { BulkKeyApi } from "../../support/bulk-key-api";
import { LocalizationApi, TranslationsPage } from "../../support/pages/translations.page";
import { openTranslations } from "../../support/localization-helpers";
import {
  BYTES_PER_MB,
  IMPORT_MAX_FILE_BYTES,
  ImportReviewApi,
  holdReviewStatus,
  isPresignRequest,
  isPreviewRequest,
  readImportFileLimit,
  toLimitMb,
  type ImportFileLimit,
} from "../../support/import-review-api";
import {
  writeFileOfSize,
  writeKeysCsv,
  writeTooManyKeysFile,
} from "../../test-data/import-wizard/generate-too-many";

// blocks-os-net-react#305 (story #298, Phase 2 of 2), spec §10: the worker analyses an import file in the
// background. Review answers "analysing" at once, the dialog shows "Analysing file…" and then the review;
// the dialog can be closed meanwhile (page toast, reopen on the review), a failed review is shown again on
// reopen and retried without uploading, Cancel and a new review end the old one. Runs on dev after the
// merge, on the e2e Localization project. Reopening shows the account's newest open review (D17), so each
// step ends the review it started, and the cleanup cancels any review left open.

const FIXTURES = path.resolve(__dirname, "../../test-data/import-wizard");
const fixture = (name: string) => path.join(FIXTURES, name);
// mixed.json and bad-columns.csv name these modules (as in import-keys-wizard.spec.ts).
const MODULE = "e2e-import-wizard";
const NEW_MODULE = "e2e-import-wizard-app";
// Modules only the generated files name; never imported, removed if an earlier run left them.
const GENERATED_MODULE = "e2e-import-bg-298";

const VIEWPORTS = [
  { width: 1440, height: 900 },
  { width: 360, height: 800 },
];

async function chooseFile(page: Page, filePath: string) {
  await page.getByRole("button", { name: "Choose File" }).setInputFiles(filePath);
}

async function openWizard(page: Page, translations: TranslationsPage) {
  await openTranslations(page);
  await translations.expectPageLoaded();
  await translations.openImportExportMenu();
  await translations.openImportKeysModal();
}

/** The empty file step: no earlier review was opened (the "Choose File" button is there). */
async function expectEmptyFileStep(page: Page) {
  await expect(page.getByTestId("import-loading-open-review")).toBeHidden({ timeout: 30_000 });
  await expect(page.getByRole("button", { name: "Choose File" })).toBeAttached();
  await expect(page.getByTestId("import-file-error")).toBeHidden();
}

/** Reviewer screenshots (step 9): light, at 1440×900 and 360×800, back to 1440×900 after. */
async function reviewerScreenshots(page: Page, name: string) {
  for (const viewport of VIEWPORTS) {
    await page.setViewportSize(viewport);
    const scrolls = await page.evaluate(
      () => document.documentElement.scrollWidth > document.documentElement.clientWidth,
    );
    expect(scrolls, `no horizontal page scroll at ${viewport.width}px`).toBe(false);
    await test.info().attach(`${name}-${viewport.width}`, {
      body: await page.screenshot(),
      contentType: "image/png",
    });
  }
  await page.setViewportSize(VIEWPORTS[0]);
}

/** Clicks Review and returns the preview's request and answer (the review it started). */
async function startReview(page: Page, translations: TranslationsPage) {
  const answered = page.waitForResponse((response) => isPreviewRequest(response.request()), {
    timeout: 60_000,
  });
  const clicked = Date.now();
  await translations.clickReviewChanges();
  const response = await answered;
  const elapsed = Date.now() - clicked;
  const body = (await response.json()) as { reviewId?: string; status?: string; fileId?: string };
  const { fileId } = response.request().postDataJSON() as { fileId: string };
  return { status: response.status(), body, fileId, elapsed };
}

/** Removes the modules this spec can create, whatever state an earlier run left. */
async function cleanUpModules(api: LocalizationApi) {
  for (const name of [MODULE, NEW_MODULE, GENERATED_MODULE]) {
    const id = await api.moduleId(name);
    if (id) await api.deleteModule(id);
  }
}

test.describe("Import keys: background review (#305)", () => {
  test("analysing state, close and reopen, failed review retried without upload, cancel and replace", async ({
    page,
  }) => {
    test.setTimeout(900_000);
    await page.emulateMedia({ colorScheme: "light" });
    await page.setViewportSize(VIEWPORTS[0]);
    const translations = new TranslationsPage(page);
    const api = await LocalizationApi.capture(page);
    const reviews = new ImportReviewApi(await BulkKeyApi.capture(page));
    await reviews.cancelOpenReviews();
    await cleanUpModules(api);

    const presigns: Request[] = [];
    const previews: Request[] = [];
    page.on("request", (request) => {
      if (isPresignRequest(request)) presigns.push(request);
      if (isPreviewRequest(request)) previews.push(request);
    });

    try {
      let limit: ImportFileLimit | undefined;

      await test.step("1. File step limit line: min(storage limit, 49 MB) (H10; step 9 screenshots)", async () => {
        limit = await readImportFileLimit(page, () => openWizard(page, translations));
        test.info().annotations.push({
          type: "H10 expected limit",
          description: `${limit.limitLine} (storage ${
            limit.storageBytes === null ? "unreadable" : `${toLimitMb(limit.storageBytes)} MB`
          })`,
        });
        await expectEmptyFileStep(page);
        await expect(page.getByText(limit.limitLine)).toBeVisible();
        await reviewerScreenshots(page, "305-step1-file-step-limit");
      });

      await test.step("2. 50,001 keys: analysing, then refused on the file step (C1)", async () => {
        const tooMany = writeTooManyKeysFile(
          test.info().outputPath("too-many-keys.csv"),
          GENERATED_MODULE,
        );
        expect(fs.statSync(tooMany).size, "the generated file stays ≤ 4 MB").toBeLessThanOrEqual(
          4 * BYTES_PER_MB,
        );
        await chooseFile(page, tooMany);
        const held = await holdReviewStatus(page);
        try {
          const started = await startReview(page, translations);
          expect(started.status).toBe(200);
          expect(started.body.status).toBe("analysing");
          await expect(page.getByTestId("import-analysing")).toContainText("Analysing file…");
        } finally {
          await held.release();
        }
        await translations.expectFileError("more than 50,000 keys");
        await expect(page.getByText("too-many-keys.csv", { exact: true })).toBeVisible();
      });

      await test.step("3. Background review of mixed.json: analysing → review → Done (H1, H2, H3; step 9 screenshots)", async () => {
        const moduleId = await api.createModule(MODULE);
        await api.createKey({
          keyName: "btn.save",
          moduleId,
          culture: "en-US",
          value: "Save",
          translations: [{ culture: "de-DE", value: "Speichern" }],
        });
        await translations.removeUploadedFile();
        await chooseFile(page, fixture("mixed.json"));
        const held = await holdReviewStatus(page);
        try {
          const started = await startReview(page, translations);
          // H1: answered at once (≤ 5 s) with the new review, analysing.
          expect(started.status).toBe(200);
          expect(started.body.status).toBe("analysing");
          expect(started.body.reviewId).toBeTruthy();
          test.info().annotations.push({
            type: "H1 preview answer (ms, click to answer)",
            description: String(started.elapsed),
          });
          expect(started.elapsed).toBeLessThanOrEqual(5_000);
          // H3: "Analysing file…" with the file name and Cancel; Import disabled, Back hidden.
          const analysing = page.getByTestId("import-analysing");
          await expect(analysing).toHaveAttribute("aria-live", "polite");
          await expect(analysing).toContainText("Analysing file…");
          await expect(analysing).toContainText(
            "You can close this dialog. You will be notified when the file is ready to review.",
          );
          await expect(page.getByTestId("import-analysing-file")).toHaveText("mixed.json");
          await expect(page.getByTestId("import-cancel-analysis")).toHaveText("Cancel");
          await expect(translations.importSubmitButton()).toBeDisabled();
          await expect(
            translations.importDialog().getByRole("button", { name: "Back" }),
          ).toHaveCount(0);
          await reviewerScreenshots(page, "305-step3-analysing");
        } finally {
          await held.release();
        }
        // H2/H3: today's review screen once the analysis is ready.
        await translations.expectReviewLoaded();
        await expect(page.getByTestId("import-review-summary")).toHaveText(
          "3 keys: 1 new, 1 changed, 1 blocked 1 new module.",
        );
        await expect(translations.importSubmitButton()).toHaveText("Import 2 keys");
        expect(await translations.importReviewedKeysIfAny()).toBe("started");
        await translations.expectImportResult();
        await expect(page.getByTestId("import-result-created")).toContainText("1");
        await expect(page.getByTestId("import-result-updated")).toContainText("1");
        await translations.closeImportDialogFooter();
      });

      await test.step("4. Close while analysing → page toast → reopen on the review (H4)", async () => {
        const bulk = writeKeysCsv(
          test.info().outputPath("bulk-25000.csv"),
          25_000,
          GENERATED_MODULE,
        );
        expect(fs.statSync(bulk).size, "the generated file stays ≤ 3 MB").toBeLessThanOrEqual(
          3 * BYTES_PER_MB,
        );
        await openWizard(page, translations);
        // The review of step 3 was imported: nothing is open.
        await expectEmptyFileStep(page);
        await chooseFile(page, bulk);
        const started = await startReview(page, translations);
        expect(started.body.status).toBe("analysing");
        await expect(page.getByTestId("import-analysing")).toBeVisible();
        await page.keyboard.press("Escape");
        await expect(translations.importDialog()).toBeHidden();
        await expect(page.getByText("Your import file is ready to review").first()).toBeVisible({
          timeout: 120_000,
        });
        await expect(
          page.getByText(/Open Import keys to review .*bulk-25000\.csv\./).first(),
        ).toBeVisible();

        await translations.openImportExportMenu();
        await translations.openImportKeysModal();
        await translations.expectReviewLoaded();
        await expect(page.getByTestId("import-review-summary")).toContainText(/25,?000 keys/);
        await expect(page.getByTestId("import-review-summary")).toContainText(/25,?000 new/);
        await translations.closeImportDialogFooter();
        // Not imported: ended so the next step opens on the empty file step.
        await reviews.cancel(started.body.reviewId!);
        await reviews.expectGone(started.body.reviewId!, "the cancelled 25,000-key review");
      });

      await test.step("5. Failed review: toast, reopen on the file step, Review without upload (H14, C4)", async () => {
        await openWizard(page, translations);
        await expectEmptyFileStep(page);
        await chooseFile(page, fixture("bad-columns.csv"));
        const first = await startReview(page, translations);
        expect(first.body.status).toBe("analysing");
        // Closed at once; if the failure already shows in the dialog, it is not a page toast.
        const shownInDialog = await page.getByTestId("import-file-error").isVisible();
        await page.keyboard.press("Escape");
        await expect(translations.importDialog()).toBeHidden();
        if (shownInDialog) {
          test.info().annotations.push({
            type: "H14 toast",
            description: "the analysis failed before the dialog closed; the dialog showed it",
          });
        } else {
          await expect(
            page.getByText("Your import file could not be analysed").first(),
          ).toBeVisible({ timeout: 120_000 });
        }

        await translations.openImportExportMenu();
        await translations.openImportKeysModal();
        // Step 1 with the review's file, its missing-columns error and the column it names.
        await translations.expectFileError("missing required columns");
        await expect(page.getByTestId("import-file-error")).toContainText("KeyName");
        await expect(page.getByText("bad-columns.csv", { exact: true })).toBeVisible();
        await expect(page.getByRole("listitem").filter({ hasText: "Choose file" })).toHaveAttribute(
          "aria-current",
          "step",
        );

        // Review retries with the stored file: no new upload, the first preview's file id.
        const presignsBefore = presigns.length;
        const retry = await startReview(page, translations);
        expect(retry.fileId).toBe(first.fileId);
        expect(retry.body.status).toBe("analysing");
        await translations.expectFileError("missing required columns");
        await expect(page.getByTestId("import-file-error")).toContainText("KeyName");
        expect(presigns).toHaveLength(presignsBefore);

        // The failed review expires by itself (C18 is server-only); ended now for the next steps.
        await translations.closeImportDialogFooter();
        await reviews.cancelOpenReviews();
      });

      await test.step("6. Cancel during analysis; a new review replaces the open one (H5, H6, C5)", async () => {
        const small = writeKeysCsv(test.info().outputPath("small.csv"), 3, GENERATED_MODULE);
        await openWizard(page, translations);
        await expectEmptyFileStep(page);
        await chooseFile(page, small);
        const held = await holdReviewStatus(page);
        try {
          // H5/C5: Cancel deletes the review; the file step keeps the file.
          const cancelled = await startReview(page, translations);
          expect(cancelled.body.status).toBe("analysing");
          const cancelRequest = page.waitForRequest(
            (request) =>
              request.method() === "POST" && request.url().endsWith("/Key/UilmImportCancelReview"),
          );
          await page.getByTestId("import-cancel-analysis").click();
          const cancelBody = (await cancelRequest).postDataJSON() as { reviewId: string };
          expect(cancelBody.reviewId).toBe(cancelled.body.reviewId);
          await expect(page.getByText("small.csv", { exact: true })).toBeVisible();
          await expect(translations.reviewChangesButton()).toBeEnabled();
          await expect
            .poll(async () => (await reviews.review(cancelled.body.reviewId!)).status, {
              timeout: 30_000,
            })
            .toBe(404);
          await reviews.expectGone(cancelled.body.reviewId!, "the cancelled review");

          // Review again: no new upload. Then H6: a second preview replaces review A.
          const presignsBefore = presigns.length;
          const reviewA = await startReview(page, translations);
          expect(reviewA.body.status).toBe("analysing");
          expect(reviewA.fileId).toBe(cancelled.fileId);
          expect(presigns).toHaveLength(presignsBefore);
          const reviewB = await reviews.preview(reviewA.fileId);
          expect(reviewB.status).toBe(200);
          expect(reviewB.body.status).toBe("analysing");
          expect(reviewB.body.reviewId).not.toBe(reviewA.body.reviewId);
          await reviews.expectGone(reviewA.body.reviewId!, "review A after review B started");
          const open = await reviews.openReview();
          expect(open.body.reviewId, "review B is the open review").toBe(reviewB.body.reviewId);
        } finally {
          await held.release();
        }
        // The dialog's review A is gone: back to the file step.
        await expect(page.getByText("The review expired.").first()).toBeVisible({
          timeout: 30_000,
        });
        await expect(page.getByText("small.csv", { exact: true })).toBeVisible();
        await translations.closeImportDialogFooter();
        await reviews.cancelOpenReviews();
      });

      await test.step("7. A key changed after the review → refused and reviewed again (C6)", async () => {
        const moduleId = await api.moduleId(MODULE);
        expect(moduleId, "step 3 created the module").toBeTruthy();
        const file = test.info().outputPath("changed-after-review.json");
        fs.writeFileSync(
          file,
          JSON.stringify([
            {
              Module: MODULE,
              KeyName: "btn.save",
              Resources: [{ Culture: "en-US", Value: `Save ${Date.now()}` }],
            },
          ]),
        );
        await openWizard(page, translations);
        await expectEmptyFileStep(page);
        await chooseFile(page, file);
        await startReview(page, translations);
        await translations.expectReviewLoaded();
        await expect(page.getByTestId("import-review-summary")).toContainText("1 changed");

        const key = await api.findKey("btn.save", moduleId!);
        expect(key).toBeTruthy();
        await api.updateKey(key!, {
          resources: [
            ...(key!.resources ?? []).filter((resource) => resource.culture !== "en-US"),
            { culture: "en-US", value: `Saved ${Date.now()}` },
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
        await translations.expectReviewLoaded();
        await translations.closeImportDialogFooter();
        await reviews.cancelOpenReviews();
      });

      await test.step("8. A file over the project's storage limit → storage message (C11)", async () => {
        const storageBytes = limit?.storageBytes ?? null;
        if (storageBytes === null || storageBytes >= IMPORT_MAX_FILE_BYTES) {
          test.info().annotations.push({
            type: "C11 skipped",
            description:
              storageBytes === null
                ? "the storage configurations could not be read; the limit is the import's 49 MB"
                : `the storage limit (${toLimitMb(storageBytes)} MB) is not below 49 MB`,
          });
          return;
        }
        const over = writeFileOfSize(
          test.info().outputPath("over-storage-limit.csv"),
          storageBytes + BYTES_PER_MB,
        );
        await openWizard(page, translations);
        await expectEmptyFileStep(page);
        const presignsBefore = presigns.length;
        await chooseFile(page, over);
        await translations.expectFileError(
          `This file is larger than your project's storage limit (${toLimitMb(storageBytes)} MB). ` +
            "A project admin can raise it in Storage settings.",
        );
        expect(presigns).toHaveLength(presignsBefore);
        await translations.closeImportDialogFooter();
      });
    } finally {
      await test.step("10. Cleanup: open reviews and the spec's modules", async () => {
        await reviews.cancelOpenReviews();
        await cleanUpModules(api);
      });
    }
  });
});

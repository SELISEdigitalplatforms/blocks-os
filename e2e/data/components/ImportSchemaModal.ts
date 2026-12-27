import { type Page, type Locator, type Request, expect } from "@playwright/test";
import { waitVisible } from "../support/wait-visible";

/**
 * The schema import dialog. #100 (import review dialog, D14): three steps — "Choose file"
 * (Template, file, "Review changes"), "Review changes" (one row per schema with a status chip,
 * "Import N schema(s)") and Done ("Import started" until this import's notification, then the
 * result groups Created/Updated/Unchanged/Skipped/Failed indexes and "Close"). "Upload" is gone.
 */
export class ImportSchemaModal {
  constructor(private page: Page) {}

  isDialogOpen(timeout = 5_000): Promise<boolean> {
    return waitVisible(this.getDialog(), timeout);
  }

  getDialog(): Locator {
    return this.page.getByRole("dialog");
  }

  /** The page bar's Import button (exact: "Import" alone, not a dialog button). */
  getOpenButton(): Locator {
    return this.page.getByRole("button", { name: "Import", exact: true }).first();
  }

  /** #100: the step-1 button that uploads the file and runs the review (was "Upload"). */
  getReviewChangesButton(): Locator {
    return this.getDialog().getByRole("button", { name: "Review changes", exact: true });
  }

  getCancelButton(): Locator {
    return this.getDialog().getByRole("button", { name: "Cancel", exact: true });
  }

  getCloseButton(): Locator {
    return this.getDialog().getByRole("button", { name: "Close", exact: true }).last();
  }

  getTemplateDownloadButton(): Locator {
    return this.getDialog().getByRole("button", { name: "Template" });
  }

  getFileInput(): Locator {
    return this.getDialog().locator('input[type="file"]');
  }

  /** The review row of one schema (import-review-row.tsx: data-schema = schema name). */
  getRow(schemaName: string): Locator {
    return this.getDialog().locator(
      `[data-testid="import-review-row"][data-schema="${schemaName.replace(/["\\]/g, "\\$&")}"]`,
    );
  }

  getRowStatus(schemaName: string): Locator {
    return this.getRow(schemaName).getByTestId("import-status-chip");
  }

  getRowCheckbox(schemaName: string): Locator {
    return this.getRow(schemaName).getByRole("checkbox");
  }

  /** "Import 1 schema" / "Import N schemas" (IMPORT_SCHEMA_MODAL.IMPORT_SCHEMAS). */
  getImportButton(): Locator {
    return this.getDialog().getByRole("button", { name: /^Import \d+ schemas?$/ });
  }

  getShowChangesButton(schemaName: string): Locator {
    return this.getDialog().getByRole("button", { name: `Show changes for ${schemaName}` });
  }

  getStarted(): Locator {
    return this.getDialog().getByTestId("import-started");
  }

  getResultGroup(
    group: "created" | "updated" | "unchanged" | "skipped" | "failed-indexes",
  ): Locator {
    return this.getDialog().getByTestId(`import-result-${group}`);
  }

  async open(): Promise<void> {
    await expect(this.getOpenButton()).toBeVisible({ timeout: 15_000 });
    await this.getOpenButton().click();
    await expect(this.getDialog()).toBeVisible({ timeout: 30_000 });
  }

  async chooseFile(filePath: string): Promise<void> {
    await this.getFileInput().setInputFiles(filePath);
    await expect(this.getReviewChangesButton()).toBeEnabled({ timeout: 10_000 });
  }

  /**
   * Clicks "Review changes" and returns the preview request (its body carries the uploaded
   * file's `fileId`) once the review step shows its rows.
   */
  async reviewChanges(): Promise<Request> {
    const preview = this.page.waitForRequest(
      (r) =>
        r.method() === "POST" &&
        new URL(r.url()).pathname.endsWith("/schema-exchange/import/preview"),
      { timeout: 60_000 },
    );
    await this.getReviewChangesButton().click();
    const request = await preview;
    await expect(this.getDialog().getByTestId("import-review-summary")).toBeVisible({
      timeout: 30_000,
    });
    return request;
  }

  async chooseAndReview(filePath: string): Promise<Request> {
    await this.chooseFile(filePath);
    return this.reviewChanges();
  }

  async expectRowStatus(
    schemaName: string,
    status: "New" | "Changed" | "Unchanged" | "Blocked",
    timeout = 30_000,
  ): Promise<void> {
    await expect(this.getRowStatus(schemaName)).toHaveText(status, { timeout });
  }

  /** Clicks the Import button and returns the apply request (POST .../schema-exchange/import). */
  async importSelected(): Promise<Request> {
    const apply = this.page.waitForRequest(
      (r) => r.method() === "POST" && new URL(r.url()).pathname.endsWith("/schema-exchange/import"),
      { timeout: 30_000 },
    );
    await this.getImportButton().click();
    return apply;
  }

  async close(): Promise<void> {
    const dialog = this.getDialog();
    if (await waitVisible(this.getCloseButton(), 1_000)) {
      await this.getCloseButton().click();
    } else if (await waitVisible(this.getCancelButton(), 1_000)) {
      await this.getCancelButton().click();
    } else {
      await this.page.keyboard.press("Escape");
    }
    await expect(dialog).toBeHidden({ timeout: 15_000 });
  }

  async cancel(): Promise<void> {
    await this.getCancelButton().click();
    await expect(this.getDialog()).toBeHidden({ timeout: 10_000 });
  }

  async downloadTemplate(): Promise<string> {
    const [download] = await Promise.all([
      this.page.waitForEvent("download"),
      this.getTemplateDownloadButton().click(),
    ]);
    return download.path();
  }

  /** #100: "Review changes" stays disabled until a file is chosen. */
  async assertRequiresFileBeforeProceeding(): Promise<void> {
    await expect(this.getReviewChangesButton()).toBeDisabled();
    await this.cancel();
  }
}

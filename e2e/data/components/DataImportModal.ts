import { type Locator, type Page, expect } from "@playwright/test";

/**
 * #386 (story #362 Phase 2): the Data tab's "Import data" toolbar button and its modal
 * (import-data/import-data-modal.tsx): title "Import data into <schema>", notes, the drop zone's
 * hidden file input, "Download sample JSON", Cancel/Close and Import, the inline error
 * (`role="alert"`), the running status and the failure view.
 */
export class DataImportModal {
  constructor(private page: Page) {}

  toolbarButton(): Locator {
    return this.page.getByRole("button", { name: "Import data", exact: true });
  }

  /** The text the toolbar button's `aria-describedby` points at (its disabled reason), or "". */
  async toolbarReason(): Promise<string> {
    const id = await this.toolbarButton().getAttribute("aria-describedby");
    if (!id) return "";
    return (await this.page.locator(`[id="${id}"]`).textContent()) ?? "";
  }

  dialog(): Locator {
    return this.page.getByRole("dialog").filter({ hasText: "Import data into" });
  }

  title(schemaName: string): Locator {
    return this.dialog().getByRole("heading", { name: `Import data into ${schemaName}` });
  }

  notes(): Locator {
    return this.dialog().getByTestId("data-import-notes");
  }

  sampleLink(): Locator {
    return this.dialog().getByRole("button", { name: "Download sample JSON" });
  }

  dropZone(): Locator {
    return this.dialog().getByRole("button", { name: "Choose a JSON file to import" });
  }

  fileInput(): Locator {
    return this.dialog().getByTestId("data-import-file-input");
  }

  submit(): Locator {
    return this.dialog().getByTestId("data-import-submit");
  }

  cancel(): Locator {
    return this.dialog().getByTestId("data-import-cancel");
  }

  error(): Locator {
    return this.dialog().getByTestId("data-import-error");
  }

  running(): Locator {
    return this.dialog().getByTestId("data-import-running");
  }

  failure(): Locator {
    return this.dialog().getByTestId("data-import-failure");
  }

  failureItems(): Locator {
    return this.dialog().getByTestId("data-import-errors").getByRole("listitem");
  }

  async open(): Promise<void> {
    await expect(this.toolbarButton()).toBeEnabled({ timeout: 30_000 });
    await this.toolbarButton().click();
    await expect(this.dialog()).toBeVisible({ timeout: 15_000 });
    // The storage limit is read once the modal opens; Import stays disabled until it answers.
    await expect(this.dialog().getByText("Checking your project's storage limit…")).toBeHidden({
      timeout: 30_000,
    });
  }

  /** Chooses `filePath` through the drop zone's file input and waits for its name to show. */
  async choose(filePath: string, fileName: string): Promise<void> {
    await this.fileInput().setInputFiles(filePath);
    await expect(this.dialog().getByTestId("data-import-chosen-file")).toHaveText(fileName);
  }

  async close(): Promise<void> {
    await this.cancel().click();
    await expect(this.dialog()).toBeHidden({ timeout: 15_000 });
  }
}

import { type Page, type Locator, expect } from "@playwright/test";
import { waitVisible } from "../support/wait-visible";

export class ExportSchemaModal {
  constructor(private page: Page) {}

  isDialogOpen(timeout = 5_000): Promise<boolean> {
    return waitVisible(this.page.getByRole("dialog"), timeout);
  }

  getDialog(): Locator {
    return this.page.getByRole("dialog");
  }

  getSelectFileTypeButton(): Locator {
    return this.getDialog().getByRole("button", { name: "Select file type" });
  }

  getDownloadCheckbox(): Locator {
    return this.getDialog().getByLabel("Download");
  }

  getConfirmExportButton(): Locator {
    return this.getDialog().getByRole("button", { name: "Export", exact: true });
  }

  getNextButton(): Locator {
    return this.getDialog().getByRole("button", { name: "Next", exact: true });
  }

  getStepHeading(name: "Schemas" | "Include" | "File type"): Locator {
    return this.getDialog().getByRole("heading", { name, exact: true });
  }

  /**
   * #98 (export modal, D14/A1): three steps "Schemas" (All/Selected, Next), "Include" (four options,
   * "Select file type") and "File type" (JSON, Download, Export); it replaces assertTwoStepWizard.
   */
  async assertThreeStepWizard(): Promise<void> {
    await expect(this.getStepHeading("Schemas")).toBeVisible({ timeout: 10_000 });
    await expect(this.getDialog().getByRole("radio", { name: "All schemas" })).toBeChecked();
    await this.getNextButton().click();
    await expect(this.getStepHeading("Include")).toBeVisible({ timeout: 10_000 });
    await expect(this.getSelectFileTypeButton()).toBeVisible();
    await this.getSelectFileTypeButton().click();
    await expect(this.getStepHeading("File type")).toBeVisible({ timeout: 10_000 });
    await expect(this.getConfirmExportButton()).toBeVisible();
  }

  async exportWithDefaultOptions(): Promise<void> {
    // #98: step 1 (Schemas) comes before the include options.
    if (await waitVisible(this.getNextButton(), 5_000)) {
      await this.getNextButton().click();
    }
    const selectButton = this.getSelectFileTypeButton();
    if (await waitVisible(selectButton, 5_000)) {
      await selectButton.click();
    }

    const downloadCheckbox = this.getDownloadCheckbox();
    await expect(downloadCheckbox).toBeVisible({ timeout: 10_000 });
    await expect(downloadCheckbox).toBeChecked();

    const exportButton = this.getConfirmExportButton();
    await expect(exportButton).toBeEnabled({ timeout: 10_000 });
    await exportButton.click();
  }

  async assertExportInProgress(): Promise<void> {
    await expect(this.page.getByText("Export in progress").first()).toBeVisible({
      timeout: 15_000,
    });
    await expect(this.getDialog()).toBeHidden({ timeout: 10_000 });
  }
}

import { type Locator, type Page, expect } from "@playwright/test";

export type ExportFormat = "JSON" | "XLSX" | "CSV" | "XLF";

/**
 * The "Export keys" dialog (SPEC24): Modules, then Languages, then File. Each step has an "All / Selected" choice,
 * a heading "Step {n} of 3 · {name}" and Back/Next (Export on the last step).
 */
export class ExportKeysDialog {
  readonly dialog: Locator;
  readonly heading: Locator;
  readonly next: Locator;
  readonly back: Locator;
  readonly exportButton: Locator;
  readonly search: Locator;
  readonly selectAll: Locator;
  readonly error: Locator;

  constructor(readonly page: Page) {
    this.dialog = page.getByRole("dialog", { name: "Export keys" });
    this.heading = this.dialog.getByRole("heading", { level: 3 });
    this.next = this.dialog.getByRole("button", { name: "Next" });
    this.back = this.dialog.getByRole("button", { name: "Back" });
    this.exportButton = this.dialog.getByRole("button", { name: /^(Export|Exporting…)$/ });
    this.search = this.dialog.getByPlaceholder("Search modules");
    this.selectAll = this.dialog.getByRole("checkbox", { name: "Select all" });
    this.error = this.dialog.getByRole("alert");
  }

  async expectStep(step: 1 | 2 | 3, name: "Modules" | "Languages" | "File") {
    await expect(this.heading).toHaveText(`Step ${step} of 3 · ${name}`);
  }

  async chooseScope(
    label: "All modules" | "Selected modules" | "All languages" | "Selected languages",
  ) {
    await this.dialog.getByRole("radio", { name: label }).click();
  }

  item(name: string | RegExp): Locator {
    // A module name matches exactly: other specs' modules can contain it (e.g. "e2e-spec8-auth-…" vs "auth").
    return this.dialog.getByRole(
      "checkbox",
      typeof name === "string" ? { name, exact: true } : { name },
    );
  }

  async tick(name: string | RegExp) {
    await this.item(name).click();
  }

  async expectSelectedCount(count: number) {
    // `count` is a number, so the pattern holds no input; getByText needs a RegExp to wait for this text.
    await expect(this.dialog.getByText(new RegExp(`^${count} of \\d+ selected$`))).toBeVisible(); // nosemgrep: javascript.lang.security.audit.detect-non-literal-regexp.detect-non-literal-regexp
  }

  /** The module names the Selected list shows (with no search). */
  async moduleNames(): Promise<string[]> {
    const labels = this.dialog.locator("li label");
    await expect(labels.first()).toBeVisible({ timeout: 15_000 });
    return (await labels.allTextContents()).map((name) => name.trim()).filter(Boolean);
  }

  async chooseFormat(format: ExportFormat) {
    await this.dialog.getByRole("radio", { name: format }).click();
    await expect(this.dialog.getByRole("radio", { name: format })).toBeChecked();
  }

  async export() {
    await expect(this.exportButton).toBeEnabled();
    await this.exportButton.click();
  }

  /** Steps through with the defaults or the given choices and presses Export on step 3. */
  async exportWith(
    choices: { modules?: string[]; languages?: RegExp[]; format?: ExportFormat } = {},
  ) {
    if (choices.modules?.length) {
      await this.chooseScope("Selected modules");
      for (const name of choices.modules) {
        await this.search.fill(name);
        await this.tick(name);
      }
      await this.search.fill("");
    }
    await this.next.click();
    await this.expectStep(2, "Languages");
    if (choices.languages?.length) {
      await this.chooseScope("Selected languages");
      for (const name of choices.languages) await this.tick(name);
    }
    await expect(this.next).toBeEnabled({ timeout: 15_000 });
    await this.next.click();
    await this.expectStep(3, "File");
    if (choices.format) await this.chooseFormat(choices.format);
    await this.export();
  }
}
